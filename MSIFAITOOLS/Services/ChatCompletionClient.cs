using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace MSIFAITOOLS.Services
{
    /// <summary>可重试的接口异常（超时、限流、5xx）。</summary>
    internal sealed class AiTransientException : Exception
    {
        public AiTransientException(string message, Exception innerException)
            : base(message, innerException)
        {
        }

        /// <summary>
        /// 服务端要求的等待秒数（<c>429</c> 响应头 <c>Retry-After</c>）；没给时为 <c>null</c>。
        /// 有值就按它等，比固定退避更准（等不够会继续被限流，等太久白等）。
        /// </summary>
        public double? RetryAfterSeconds { get; set; }
    }

    /// <summary>
    /// 多轮对话中的一条消息（<see cref="Role"/> = <c>system</c> / <c>user</c> / <c>assistant</c>）。
    /// 供 <see cref="ChatCompletionClient"/> 的「多轮对话」重载传递历史记录。
    /// </summary>
    internal sealed class ChatCompletionMessage
    {
        public ChatCompletionMessage(string role, string content)
        {
            Role = string.IsNullOrEmpty(role) ? "user" : role;
            Content = content ?? string.Empty;
        }

        /// <summary>角色：<c>system</c> / <c>user</c> / <c>assistant</c>。</summary>
        public string Role { get; private set; }

        /// <summary>消息正文。</summary>
        public string Content { get; private set; }

        public static ChatCompletionMessage User(string content)
        {
            return new ChatCompletionMessage("user", content);
        }

        public static ChatCompletionMessage Assistant(string content)
        {
            return new ChatCompletionMessage("assistant", content);
        }
    }

    /// <summary>
    /// AI 调用客户端：按 <see cref="AiApiOptions.Provider"/> 分派到三种后端之一。
    /// <list type="bullet">
    ///   <item><b>云端接口</b>（默认）：OpenAI 兼容的 <c>/chat/completions</c>，只依赖 .NET Framework 自带的
    ///         HttpClient；请求体手工拼装、响应体用 JavaScriptSerializer 解析，避免额外 NuGet 依赖。</item>
    ///   <item><b>Cloudflare AI Gateway</b>：端点按令牌类型自动选（见 <see cref="AiApiOptions"/> 构造函数）：
    ///         <c>cfut_…</c> 网关令牌 → 网关统一入口 <c>https://gateway.ai.cloudflare.com/v1/{账号}/{网关}</c> +
    ///         <c>cf-aig-authorization</c>，请求体是「步骤数组」（<c>provider: compat</c> +
    ///         <c>endpoint: chat/completions</c>，与 ai-gateway-provider 的写法一致）；
    ///         普通 API 令牌 → <c>https://api.cloudflare.com/client/v4/accounts/{账号}/ai/v1/chat/completions</c> +
    ///         <c>Authorization</c> + <c>cf-aig-gateway-id</c>；两种方式的响应都是 OpenAI 格式（顺带兼容 Workers AI 原生
    ///         <c>/ai/run</c> 的 <c>{"result":{"response":"…"}}</c> 写法）。</item>
    ///   <item><b>本机 Claude Code CLI</b>：把同样的系统 / 用户提示词交给本机的 <c>claude -p</c>
    ///         （见 <see cref="ClaudeCodeCliClient"/>），不需要 API Key，适合本机已登录 Claude Code
    ///         （含 Google Cloud 等第三方认证）的现场。</item>
    /// </list>
    /// 上层调用方（AI 分析 / CMD 分析各步骤）只看到本类的 <see cref="Complete"/>，
    /// 切换调用方式不需要改动它们的代码。
    /// </summary>
    internal sealed class ChatCompletionClient
    {
        /// <summary>进程内共享的 HttpClient（复用连接，避免端口耗尽）。</summary>
        private static readonly HttpClient SharedClient = new HttpClient();

        private const int MaxAttemptCount = 3;

        private readonly AiApiOptions _options;

        /// <summary>累计用量时加锁（AI 调用可能来自不同线程，例如后台分析与【AI 设置】的测试）。</summary>
        private static readonly object UsageLock = new object();

        /// <summary>本次运行（进程内）所有 AI 调用的累计 token 用量。</summary>
        private static readonly AiTokenUsage SessionUsage = new AiTokenUsage();

        /// <summary>
        /// 每次 <see cref="Complete"/> 成功后触发，把本次与累计 token 用量交给上层
        /// （主画面订阅后写进【运行日志】；没有订阅者时不影响调用）。
        /// </summary>
        public static event EventHandler<AiUsageEventArgs> UsageReported;

        /// <summary>本实例最近一次成功调用拿到的 token 用量（接口没返回 usage 时为 null）。</summary>
        public AiTokenUsage LastUsage { get; private set; }

        /// <summary>
        /// 最近一次调用的结束原因（OpenAI 的 <c>choices[0].finish_reason</c>）：
        /// <c>stop</c> = 正常说完；<c>length</c> = 撞到最大 token 被截断；其它值原样。
        /// 接口没给时为空字符串。
        /// </summary>
        public string LastFinishReason { get; private set; }

        /// <summary>最近一次调用的回答是否被「最大 token 数」截断（<c>finish_reason = length</c>）。</summary>
        public bool LastTruncated
        {
            get { return string.Equals(LastFinishReason, "length", StringComparison.OrdinalIgnoreCase); }
        }

        public ChatCompletionClient(AiApiOptions options)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            _options = options;

            if (options.IsClaudeCodeCli)
            {
                // 本机 CLI 不需要 API Key；可执行文件路径在第一次调用时解析，
                // 这样「先保存设置、后安装 / 登录 Claude Code」也能正常保存。
                return;
            }

            if (!options.IsConfigured)
            {
                throw new InvalidOperationException(
                    "未配置 AI 接口密钥：请在程序内【AI 设置】中填写 API Key" +
                    "（Cloudflare 时填 cfut_ 开头的令牌；也可使用 App.config 的 AiApiKey 或环境变量" +
                    " MSIF_AI_API_KEY；或把调用方式切换为「本地 Claude Code CLI」）。");
            }
        }

        /// <summary>
        /// 发送一次对话补全请求，返回助手回复的正文。
        /// 超时 / 429 / 5xx 会自动重试，其余错误直接抛出。
        /// </summary>
        /// <param name="systemPrompt">系统提示词。</param>
        /// <param name="userPrompt">用户提示词。</param>
        public string Complete(string systemPrompt, string userPrompt)
        {
            List<ChatCompletionMessage> messages = new List<ChatCompletionMessage>();
            messages.Add(ChatCompletionMessage.User(userPrompt));

            return Complete(systemPrompt, messages);
        }

        /// <summary>
        /// 发送多轮对话（system + user / assistant 消息序列），返回助手回复的正文。
        /// 超时 / 429 / 5xx 会自动重试，其余错误直接抛出。
        /// <para>
        /// 本机 Claude Code CLI 只接受「系统提示词 + 单个用户提示词」，这里把之前的对话记录
        /// 按「用户：… / 助手：…」摊平到用户提示词里（见 <see cref="FlattenMessagesForCli"/>）。
        /// </para>
        /// </summary>
        /// <param name="systemPrompt">系统提示词。</param>
        /// <param name="messages">按时间顺序排列的对话消息（最后一条应为用户消息）。</param>
        public string Complete(string systemPrompt, IList<ChatCompletionMessage> messages)
        {
            return Complete(systemPrompt, messages, CancellationToken.None, null);
        }

        /// <summary>
        /// 同上，但可以中途取消、并且边生成边把增量交给 <paramref name="onDelta"/>。
        /// <para>
        /// <paramref name="onDelta"/> 非 null 时请求体带 <c>"stream":true</c>（SSE）：
        /// 每收到一段增量就回调一次（回调在调用方所在线程，也就是后台线程里执行，
        /// 更新界面请自己 <c>BeginInvoke</c>）。服务端忽略 stream 直接返回整包 JSON 时，
        /// 也照常解析 —— 两条路径返回的都是<b>完整回答</b>。
        /// </para>
        /// <para>
        /// 取消（<paramref name="cancelToken"/>）会抛 <see cref="OperationCanceledException"/>，
        /// <b>不会</b>重试；超时 / 429 / 5xx 仍然自动重试。
        /// </para>
        /// </summary>
        public string Complete(string systemPrompt, IList<ChatCompletionMessage> messages,
            CancellationToken cancelToken, Action<string> onDelta)
        {
            if (messages == null || messages.Count == 0)
            {
                throw new ArgumentException("对话消息不能为空。", nameof(messages));
            }

            if (_options.IsClaudeCodeCli)
            {
                // 本机 Claude Code CLI：一次性把提示词交给 claude -p（详见 ClaudeCodeCliClient）
                AiTokenUsage cliUsage;
                string cliReply = ClaudeCodeCliClient.Complete(_options.ClaudeCliPath, _options.ClaudeModel,
                    _options.ClaudeCliEnvironment, systemPrompt, FlattenMessagesForCli(messages),
                    _options.TimeoutSeconds, out cliUsage);

                ReportUsage(cliUsage);

                return cliReply;
            }

            bool streaming = onDelta != null;
            string requestBody = BuildRequestBody(systemPrompt, messages, streaming);
            Exception lastError = null;

            for (int attempt = 1; attempt <= MaxAttemptCount; attempt++)
            {
                cancelToken.ThrowIfCancellationRequested();

                try
                {
                    AiTokenUsage usage;
                    string content = SendOnce(requestBody, out usage, cancelToken, streaming ? onDelta : null);

                    LastUsage = usage;

                    // 每次成功调用都把 token 用量报给上层（主画面 →【运行日志】）
                    ReportUsage(usage);

                    return content;
                }
                catch (AiTransientException ex)
                {
                    lastError = ex;

                    if (attempt < MaxAttemptCount)
                    {
                        // 429 优先按服务端给的 Retry-After 等（没有时 2s、4s 递增）
                        int waitMs = ex.RetryAfterSeconds.HasValue
                            ? (int)Math.Min(60000, Math.Max(1000, ex.RetryAfterSeconds.Value * 1000))
                            : attempt * 2000;

                        // 等待期间也要能取消（否则用户点了「停止」还要等完这段睡眠）
                        if (cancelToken.WaitHandle.WaitOne(waitMs))
                        {
                            cancelToken.ThrowIfCancellationRequested();
                        }
                    }
                }
            }

            throw new InvalidOperationException(
                "AI 接口调用失败：" + (lastError == null ? "未知原因" : lastError.Message), lastError);
        }

        /// <summary>
        /// 把多轮对话摊平成一段用户提示词（供只支持「系统提示词 + 用户提示词」的本机 Claude Code CLI 使用）。
        /// 只有一条用户消息时原样返回。
        /// </summary>
        private static string FlattenMessagesForCli(IList<ChatCompletionMessage> messages)
        {
            if (messages.Count == 1 &&
                string.Equals(messages[0].Role, "user", StringComparison.OrdinalIgnoreCase))
            {
                return messages[0].Content;
            }

            StringBuilder builder = new StringBuilder();
            builder.AppendLine("这是多轮对话的上下文。请接着阅读对话记录，回答最后一条用户消息。");
            builder.AppendLine();

            foreach (ChatCompletionMessage message in messages)
            {
                if (message == null)
                {
                    continue;
                }

                string label;

                if (string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase))
                {
                    label = "用户";
                }
                else if (string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase))
                {
                    label = "助手";
                }
                else
                {
                    label = message.Role;
                }

                builder.Append(label).Append("：").AppendLine(message.Content);
                builder.AppendLine();
            }

            return builder.ToString().TrimEnd();
        }

        /// <summary>真正发起 HTTP 请求并解析回复（同时取出 token 用量）。</summary>
        private string SendOnce(string requestBody, out AiTokenUsage usage)
        {
            return SendOnce(requestBody, out usage, CancellationToken.None, null);
        }

        /// <summary>
        /// 真正发起 HTTP 请求并解析回复。
        /// <paramref name="onDelta"/> 非 null 时按 SSE 边收边回调（见 <see cref="ReadServerSentEvents"/>）；
        /// 服务端没按 SSE 回（整包 JSON）时自动走普通解析，两条路径都返回完整回答。
        /// </summary>
        private string SendOnce(string requestBody, out AiTokenUsage usage, CancellationToken cancelToken,
            Action<string> onDelta)
        {
            usage = null;
            LastFinishReason = string.Empty;

            byte[] payload = Encoding.UTF8.GetBytes(requestBody);
            bool streaming = onDelta != null;

            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, _options.Endpoint))
            using (CancellationTokenSource timeoutSource =
                new CancellationTokenSource(TimeSpan.FromSeconds(_options.TimeoutSeconds)))
            using (CancellationTokenSource linkedSource =
                CancellationTokenSource.CreateLinkedTokenSource(cancelToken, timeoutSource.Token))
            {
                // Cloudflare 的网关域名（gateway.ai.cloudflare.com/v1/{账号}/{网关}）认证头是 cf-aig-authorization；
                // 账号级 REST 端点（…/ai/v1）用标准的 Authorization。两者不能混用：
                // cfut_ 开头的网关令牌只有 AI Gateway 权限，打账号级 REST 会返回 401 / 10000
                // （所以 AiApiOptions 已经按令牌类型自动选好端点，这里只需按域名配头）。
                bool viaCloudflareGatewayHost = AiApiOptions.IsCloudflareGatewayHost(_options.Endpoint);

                if (viaCloudflareGatewayHost)
                {
                    request.Headers.TryAddWithoutValidation("cf-aig-authorization", "Bearer " + _options.ApiKey);
                }
                else
                {
                    request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _options.ApiKey);

                    // 账号级 REST（api.cloudflare.com/…/ai/v1）：网关 ID 走 cf-aig-gateway-id
                    // （统一计费 / 缓存 / 日志都在那个网关上）；为空时不加 → 走账号的 default 网关。
                    // 网关域名是 …/v1/{账号}/{网关}，网关已经在路径里了，不需要这个头。
                    if (_options.IsCloudflare && _options.GatewayId.Length > 0)
                    {
                        request.Headers.TryAddWithoutValidation("cf-aig-gateway-id", _options.GatewayId);
                    }
                }

                request.Content = new ByteArrayContent(payload);

                // 注意：Content-Type 只写 application/json，**不能带 charset** ——
                // Cloudflare AI Gateway 会连外层 Content-Type 一起看，写成
                // “application/json; charset=utf-8” 会被判成不合法请求（网关返回 502 / 2006
                // “The provider did not return a valid response”，实测 curl 复现）。
                // 正文本身已经是 UTF-8 字节（Encoding.UTF8.GetBytes），不需要声明 charset。
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

                if (streaming)
                {
                    request.Headers.TryAddWithoutValidation("Accept", "text/event-stream");
                }

                HttpResponseMessage response = null;

                try
                {
                    // 流式：先只读响应头，正文边到边处理（否则要等整段回答生成完才拿得到）
                    response = SharedClient.SendAsync(request,
                        streaming ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead,
                        linkedSource.Token).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException ex)
                {
                    ThrowIfCancelled(cancelToken, ex);
                    throw new AiTransientException("请求超时（" + _options.TimeoutSeconds + " 秒）", ex);
                }
                catch (HttpRequestException ex)
                {
                    ThrowIfCancelled(cancelToken, ex);
                    throw new AiTransientException("网络错误：" + ex.Message, ex);
                }

                using (response)
                {
                    int statusCode = (int)response.StatusCode;

                    if (statusCode == 429 || statusCode >= 500 || !response.IsSuccessStatusCode)
                    {
                        string errorBody = ReadBodySafely(response);

                        if (statusCode == 429 || statusCode >= 500)
                        {
                            AiTransientException transient = new AiTransientException(
                                "接口返回 " + statusCode + "：" + Shorten(errorBody), null);
                            transient.RetryAfterSeconds = ReadRetryAfterSeconds(response);

                            throw transient;
                        }

                        string failure = "接口返回 " + statusCode + "：" + Shorten(errorBody);

                        if (_options.IsCloudflare && statusCode == 401)
                        {
                            failure += BuildCloudflareAuthHint(viaCloudflareGatewayHost);
                        }

                        throw new InvalidOperationException(failure);
                    }

                    if (streaming && IsEventStream(response))
                    {
                        return ReadServerSentEvents(response, onDelta, out usage, cancelToken);
                    }

                    // 非 SSE（没开流式，或者服务端忽略了 stream 直接给整包 JSON）
                    string responseText = ReadBodySafely(response);

                    // 同一个响应里既取正文，也取 token 用量（接口没返回 usage 时 usage = null）
                    Dictionary<string, object> root = ParseResponse(responseText);

                    usage = ExtractUsage(root);
                    LastFinishReason = ExtractFinishReason(root);

                    return ExtractContent(root, responseText);
                }
            }
        }

        /// <summary>取消 → 抛 <see cref="OperationCanceledException"/>（不重试）；超时仍按可重试异常处理。</summary>
        private static void ThrowIfCancelled(CancellationToken cancelToken, Exception innerException)
        {
            if (cancelToken.IsCancellationRequested)
            {
                throw new OperationCanceledException("已取消 AI 请求。", innerException, cancelToken);
            }
        }

        /// <summary>响应是不是 SSE（<c>text/event-stream</c>）。</summary>
        private static bool IsEventStream(HttpResponseMessage response)
        {
            if (response == null || response.Content == null || response.Content.Headers.ContentType == null)
            {
                return false;
            }

            string mediaType = response.Content.Headers.ContentType.MediaType ?? string.Empty;

            return mediaType.IndexOf("event-stream", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>读响应正文（读失败时返回空串，不掩盖原来的状态码错误）。</summary>
        private static string ReadBodySafely(HttpResponseMessage response)
        {
            if (response == null || response.Content == null)
            {
                return string.Empty;
            }

            try
            {
                return response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// 读 SSE 流：每行 <c>data: {...}</c> 解析出增量，拼成完整回答并回调 <paramref name="onDelta"/>。
        /// 兼容三种写法：<c>choices[0].delta.content</c>（标准）、<c>choices[0].message.content</c>
        /// （个别网关把整段消息塞在一片里）、Workers AI 原生 <c>result.response</c>。
        /// 取消时抛 <see cref="OperationCanceledException"/>（已经显示出去的部分由调用方自己保留）。
        /// </summary>
        private string ReadServerSentEvents(HttpResponseMessage response, Action<string> onDelta,
            out AiTokenUsage usage, CancellationToken cancelToken)
        {
            usage = null;
            StringBuilder full = new StringBuilder();

            // 取消时把响应 Dispose 掉：正在阻塞的 ReadLine 会立刻抛异常，不用等它自己读完
            using (cancelToken.Register(delegate
            {
                try
                {
                    response.Dispose();
                }
                catch (Exception)
                {
                }
            }))
            {
                try
                {
                    using (Stream stream = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                    using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        while (true)
                        {
                            string line;

                            try
                            {
                                line = reader.ReadLine();
                            }
                            catch (Exception)
                            {
                                // 连接断了 / 响应被取消时 Dispose → 跳出循环，下面按「取消 or 已收到的内容」处理
                                break;
                            }

                            if (line == null)
                            {
                                break;
                            }

                            if (cancelToken.IsCancellationRequested)
                            {
                                break;
                            }

                            if (line.Length == 0 || line[0] == ':')
                            {
                                continue;
                            }

                            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            string data = line.Substring(5).Trim();

                            if (data.Length == 0)
                            {
                                continue;
                            }

                            if (string.Equals(data, "[DONE]", StringComparison.OrdinalIgnoreCase))
                            {
                                break;
                            }

                            Dictionary<string, object> chunk = TryDeserializeChunk(data);

                            if (chunk == null)
                            {
                                continue;
                            }

                            AiTokenUsage chunkUsage = ExtractUsage(chunk);

                            if (chunkUsage != null)
                            {
                                usage = chunkUsage;
                            }

                            string reason = ExtractFinishReason(chunk);

                            if (reason.Length > 0)
                            {
                                LastFinishReason = reason;
                            }

                            string delta = ExtractDelta(chunk);

                            if (delta.Length == 0)
                            {
                                continue;
                            }

                            full.Append(delta);
                            onDelta(delta);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    // 下面统一判断取消
                }
                catch (ObjectDisposedException)
                {
                    // 取消时响应被 Dispose
                }
                catch (IOException)
                {
                    // 连接中断
                }
            }

            ThrowIfCancelled(cancelToken, null);

            return full.ToString();
        }

        /// <summary>解析一片 SSE 的 JSON（解析失败返回 null，继续读下一片，不让一片坏数据打断整个回答）。</summary>
        private static Dictionary<string, object> TryDeserializeChunk(string data)
        {
            try
            {
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = int.MaxValue;

                return serializer.DeserializeObject(data) as Dictionary<string, object>;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>取一片 SSE 的增量文字（delta.content，兼容 message.content / result.response）。</summary>
        private static string ExtractDelta(Dictionary<string, object> root)
        {
            if (root == null)
            {
                return string.Empty;
            }

            object choicesValue;

            if (root.TryGetValue("choices", out choicesValue))
            {
                object[] choices = choicesValue as object[];

                if (choices != null && choices.Length > 0)
                {
                    Dictionary<string, object> firstChoice = choices[0] as Dictionary<string, object>;

                    string text = ReadContentText(ReadDictionary(firstChoice, "delta"));

                    if (text == null)
                    {
                        text = ReadContentText(ReadDictionary(firstChoice, "message"));
                    }

                    if (!string.IsNullOrEmpty(text))
                    {
                        return text;
                    }
                }
            }

            string native = ReadNativeResponse(root);

            return native ?? string.Empty;
        }

        /// <summary>从 message / delta 节点里取 <c>content</c>（没有这个字段时返回 null）。</summary>
        private static string ReadContentText(Dictionary<string, object> node)
        {
            if (node == null)
            {
                return null;
            }

            object contentValue;

            if (!node.TryGetValue("content", out contentValue) || contentValue == null)
            {
                return null;
            }

            return Convert.ToString(contentValue, CultureInfo.InvariantCulture);
        }

        /// <summary>取 <c>choices[0].finish_reason</c>（没有时返回空串）。</summary>
        private static string ExtractFinishReason(Dictionary<string, object> root)
        {
            if (root == null)
            {
                return string.Empty;
            }

            object choicesValue;

            if (!root.TryGetValue("choices", out choicesValue))
            {
                return string.Empty;
            }

            object[] choices = choicesValue as object[];

            if (choices == null || choices.Length == 0)
            {
                return string.Empty;
            }

            Dictionary<string, object> firstChoice = choices[0] as Dictionary<string, object>;
            object reasonValue;

            if (firstChoice == null || !firstChoice.TryGetValue("finish_reason", out reasonValue) ||
                reasonValue == null)
            {
                return string.Empty;
            }

            return Convert.ToString(reasonValue, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        /// <summary>
        /// 读 <c>429</c> 的 <c>Retry-After</c>（秒或 HTTP 日期）、<c>retry-after-ms</c>（毫秒）。
        /// 都没有 / 解析不出来时返回 <c>null</c>（调用方退回固定退避）。
        /// </summary>
        private static double? ReadRetryAfterSeconds(HttpResponseMessage response)
        {
            if (response == null)
            {
                return null;
            }

            try
            {
                RetryConditionHeaderValue retryAfter = response.Headers.RetryAfter;

                if (retryAfter != null)
                {
                    if (retryAfter.Delta.HasValue)
                    {
                        return Math.Max(0, retryAfter.Delta.Value.TotalSeconds);
                    }

                    if (retryAfter.Date.HasValue)
                    {
                        return Math.Max(0, (retryAfter.Date.Value - DateTimeOffset.UtcNow).TotalSeconds);
                    }
                }

                string[] names = { "Retry-After", "retry-after-ms" };
                bool isMilliseconds = false;

                foreach (string name in names)
                {
                    IEnumerable<string> values;

                    if (!response.Headers.TryGetValues(name, out values))
                    {
                        continue;
                    }

                    foreach (string raw in values)
                    {
                        double parsed;

                        if (double.TryParse((raw ?? string.Empty).Trim(), NumberStyles.Float,
                            CultureInfo.InvariantCulture, out parsed) && parsed > 0)
                        {
                            return isMilliseconds ? parsed / 1000.0 : parsed;
                        }
                    }

                    isMilliseconds = true;
                }
            }
            catch (Exception)
            {
                // 头解析异常：当作没给
            }

            return null;
        }

        /// <summary>
        /// 拼装请求体：普通接口是 OpenAI 兼容的聊天请求体；Cloudflare AI Gateway 的统一入口
        /// （<see cref="AiApiOptions.IsCloudflareGatewayUniversal"/>）则包一层「步骤数组」——
        /// 与 ai-gateway-provider 的 <c>createAiGateway(createUnified(...))</c> 发出的请求完全一致
        /// （实测可用的写法）：
        /// <code>
        /// POST https://gateway.ai.cloudflare.com/v1/{账号}/{网关}
        /// cf-aig-authorization: Bearer cfut_…
        /// [{ "provider":"compat", "endpoint":"chat/completions",
        ///    "headers": { "content-type":"application/json" }, "query": { …聊天请求体… } }]
        /// </code>
        /// </summary>
        private string BuildRequestBody(string systemPrompt, IList<ChatCompletionMessage> messages)
        {
            return BuildRequestBody(systemPrompt, messages, false);
        }

        /// <summary>
        /// 同上，<paramref name="stream"/> = true 时请求体带 <c>"stream":true</c>（SSE 边生成边返回）。
        /// </summary>
        private string BuildRequestBody(string systemPrompt, IList<ChatCompletionMessage> messages, bool stream)
        {
            string chatBody = BuildChatBody(systemPrompt, messages, stream);

            if (!_options.IsCloudflareGatewayUniversal)
            {
                return chatBody;
            }

            return "[{\"provider\":\"compat\",\"endpoint\":\"chat/completions\"," +
                "\"headers\":{\"content-type\":\"application/json\"},\"query\":" + chatBody + "}]";
        }

        /// <summary>拼装 OpenAI 兼容的聊天请求体（model / temperature / max_tokens / stream / messages）。</summary>
        private string BuildChatBody(string systemPrompt, IList<ChatCompletionMessage> messages, bool stream)
        {
            StringBuilder builder = new StringBuilder();

            builder.Append("{\"model\":\"").Append(EscapeJson(NormalizeModelForEndpoint(_options.Model, _options.Endpoint))).Append("\",");
            builder.Append("\"temperature\":0,");

            // 显式给 max_tokens：不给时由接口默认值决定，有的网关默认很小 → 回答被截断却不报警。
            // options.MaxTokens ≤ 0 时不发送该字段（交给接口默认）。
            if (_options.MaxTokens > 0)
            {
                builder.Append("\"max_tokens\":")
                    .Append(_options.MaxTokens.ToString(CultureInfo.InvariantCulture)).Append(",");
            }

            builder.Append(stream ? "\"stream\":true," : "\"stream\":false,");
            builder.Append("\"messages\":[");
            builder.Append("{\"role\":\"system\",\"content\":\"").Append(EscapeJson(systemPrompt ?? string.Empty)).Append("\"}");

            foreach (ChatCompletionMessage message in messages)
            {
                if (message == null)
                {
                    continue;
                }

                builder.Append(",{\"role\":\"").Append(EscapeJson(message.Role)).Append("\",\"content\":\"")
                    .Append(EscapeJson(message.Content)).Append("\"}");
            }

            builder.Append("]}");

            return builder.ToString();
        }

        /// <summary>
        /// Cloudflare 的模型写法按端点类型不同：
        /// <list type="bullet">
        ///   <item>账号级 REST（<c>api.cloudflare.com/…/ai/v1</c>）用 <c>@cf/deepseek-ai/…</c>；</item>
        ///   <item>AI Gateway（<c>gateway.ai.cloudflare.com/v1/{账号}/{网关}</c>）用 <c>workers-ai/@cf/…</c>。</item>
        /// </list>
        /// 两种写法互相自动补齐 / 去掉前缀，用户从资料里抄哪一种都能直接用。
        /// 非 Cloudflare 地址原样返回。
        /// </summary>
        private static string NormalizeModelForEndpoint(string model, string endpoint)
        {
            if (string.IsNullOrWhiteSpace(model) || string.IsNullOrEmpty(endpoint))
            {
                return model;
            }

            const string workersAiPrefix = "workers-ai/";

            if (endpoint.IndexOf(AiApiOptions.CloudflareGatewayHost, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return model.StartsWith("@cf/", StringComparison.OrdinalIgnoreCase)
                    ? workersAiPrefix + model
                    : model;
            }

            if (endpoint.IndexOf(AiApiOptions.CloudflareApiHost, StringComparison.OrdinalIgnoreCase) >= 0 &&
                model.StartsWith(workersAiPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return model.Substring(workersAiPrefix.Length);
            }

            return model;
        }

        /// <summary>
        /// Cloudflare 返回 401 时补一句排查提示：
        /// 网关令牌（<c>cfut_</c>）只在网关域名 + <c>cf-aig-authorization</c> 下有效；
        /// 账号级 REST（<c>…/ai/v1</c>）需要「Account › Workers AI › Read」权限的 Cloudflare API 令牌
        /// （官方文档：只有 AI Gateway 权限的令牌会返回 401 / 10000）。
        /// </summary>
        private static string BuildCloudflareAuthHint(bool viaGatewayHost)
        {
            if (viaGatewayHost)
            {
                return "。排查：① 令牌要出自这个网关的 Settings → Create authentication token" +
                    "（Authenticated Gateway 令牌，cfut_ 开头）；② 网关 ID 必须是令牌所属的那个网关" +
                    "（【AI 设置】里的「网关 ID」）；③ 账号 ID 要和令牌属于同一个 Cloudflare 账号" +
                    "（网关错误码 2009 = 网关开了认证但令牌无效；2001 = 网关不存在，账号 ID / 网关 ID 写错）。";
            }

            return "。排查：账号级 /ai/v1 端点需要「Account › Workers AI › Read」权限的 Cloudflare API 令牌" +
                "（只有 AI Gateway 权限的令牌会返回 401 / 10000）；" +
                "cfut_ 开头的网关令牌只在网关地址 https://gateway.ai.cloudflare.com/v1/<账号>/<网关> 有效。";
        }

        /// <summary>把响应文本解析成 JSON 对象（失败时抛出带截断原文的异常）。</summary>
        private static Dictionary<string, object> ParseResponse(string responseText)
        {
            object parsed;

            try
            {
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                serializer.MaxJsonLength = int.MaxValue;
                parsed = serializer.DeserializeObject(responseText);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    "无法解析 AI 接口返回的 JSON：" + Shorten(responseText), ex);
            }

            Dictionary<string, object> root = parsed as Dictionary<string, object>;

            if (root == null)
            {
                throw new InvalidOperationException("AI 接口返回格式异常：" + Shorten(responseText));
            }

            ThrowIfFailed(root, responseText);

            return root;
        }

        /// <summary>
        /// Workers AI（Cloudflare）失败时会返回 <c>{"success":false,"errors":[{"code":…,"message":…}]}</c>，
        /// 有时 HTTP 状态仍是 200；这里把这种「200 但业务失败」也当错误抛出，免得日志里只看到
        /// 「没有 choices」这种看不出原因的信息。
        /// </summary>
        private static void ThrowIfFailed(Dictionary<string, object> root, string responseText)
        {
            object successValue;

            if (!root.TryGetValue("success", out successValue) || successValue == null)
            {
                return;
            }

            bool success;

            try
            {
                success = Convert.ToBoolean(successValue, CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return;
            }

            if (success)
            {
                return;
            }

            object errorsValue;
            object[] errors = root.TryGetValue("errors", out errorsValue) ? errorsValue as object[] : null;

            // AI Gateway 的错误体是 {"success":false,"error":[{"code":2009,"message":"…"}]}（单数 error）
            if (errors == null && root.TryGetValue("error", out errorsValue))
            {
                errors = errorsValue as object[];
            }

            StringBuilder detail = new StringBuilder();

            if (errors != null)
            {
                foreach (object item in errors)
                {
                    Dictionary<string, object> node = item as Dictionary<string, object>;

                    if (node == null)
                    {
                        continue;
                    }

                    object messageValue;
                    int code = ReadInt(node, "code");
                    string messageText = node.TryGetValue("message", out messageValue) && messageValue != null
                        ? Convert.ToString(messageValue, CultureInfo.InvariantCulture)
                        : string.Empty;

                    if (code == 0 && string.IsNullOrEmpty(messageText))
                    {
                        continue;
                    }

                    if (detail.Length > 0)
                    {
                        detail.Append("；");
                    }

                    if (code != 0)
                    {
                        detail.Append(code).Append(' ');
                    }

                    detail.Append(messageText);
                }
            }

            throw new InvalidOperationException("AI 接口返回失败：" +
                (detail.Length == 0 ? Shorten(responseText) : detail.ToString()));
        }

        /// <summary>
        /// 从响应 JSON 中取出 <c>choices[0].message.content</c>；
        /// 取不到时再试 Workers AI 原生 <c>/ai/run</c> 的 <c>result.response</c>（Cloudflare）。
        /// </summary>
        private static string ExtractContent(Dictionary<string, object> root, string responseText)
        {
            object choicesValue;

            if (root.TryGetValue("choices", out choicesValue))
            {
                object[] choices = choicesValue as object[];

                if (choices != null && choices.Length > 0)
                {
                    Dictionary<string, object> firstChoice = choices[0] as Dictionary<string, object>;
                    Dictionary<string, object> message = ReadDictionary(firstChoice, "message");

                    if (message != null)
                    {
                        object contentValue;

                        if (!message.TryGetValue("content", out contentValue) || contentValue == null)
                        {
                            return string.Empty;
                        }

                        return Convert.ToString(contentValue, CultureInfo.InvariantCulture);
                    }
                }
            }

            string nativeResponse = ReadNativeResponse(root);

            if (nativeResponse != null)
            {
                return nativeResponse;
            }

            throw new InvalidOperationException(
                "AI 接口返回格式异常（没有 choices[0].message.content / result.response）：" +
                Shorten(responseText));
        }

        /// <summary>
        /// Workers AI 原生格式（<c>POST …/ai/run/&lt;模型&gt;</c>）的正文在 <c>result.response</c>；
        /// 少数包装还会直接放在顶层 <c>response</c>。都没有时返回 null。
        /// </summary>
        private static string ReadNativeResponse(Dictionary<string, object> root)
        {
            object value;
            Dictionary<string, object> result = ReadDictionary(root, "result");

            if (result != null && result.TryGetValue("response", out value) && value != null)
            {
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            }

            if (root != null && root.TryGetValue("response", out value) && value != null)
            {
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            }

            return null;
        }

        /// <summary>
        /// 从响应 JSON 的 <c>usage</c> 里取 token 用量；没有 usage 或全为 0 时返回 null。
        /// <para>
        /// 兼容 OpenAI 兼容接口的常见写法：<c>prompt_tokens</c> / <c>completion_tokens</c> /
        /// <c>total_tokens</c>，明细 <c>prompt_tokens_details.cached_tokens</c>、
        /// <c>completion_tokens_details.reasoning_tokens</c>（缺了就按 0 处理）。
        /// </para>
        /// </summary>
        private static AiTokenUsage ExtractUsage(Dictionary<string, object> root)
        {
            Dictionary<string, object> usageNode = ReadDictionary(root, "usage");

            if (usageNode == null)
            {
                // Workers AI 原生格式把用量放在 result.usage 里
                usageNode = ReadDictionary(ReadDictionary(root, "result"), "usage");
            }

            if (usageNode == null)
            {
                return null;
            }

            AiTokenUsage usage = new AiTokenUsage();
            usage.PromptTokens = ReadInt(usageNode, "prompt_tokens");
            usage.CompletionTokens = ReadInt(usageNode, "completion_tokens");
            usage.TotalTokens = ReadInt(usageNode, "total_tokens");

            if (usage.TotalTokens <= 0)
            {
                usage.TotalTokens = usage.PromptTokens + usage.CompletionTokens;
            }

            Dictionary<string, object> promptDetails = ReadDictionary(usageNode, "prompt_tokens_details");

            if (promptDetails != null)
            {
                usage.CachedTokens = ReadInt(promptDetails, "cached_tokens");
            }

            Dictionary<string, object> completionDetails = ReadDictionary(usageNode, "completion_tokens_details");

            if (completionDetails != null)
            {
                usage.ReasoningTokens = ReadInt(completionDetails, "reasoning_tokens");
            }

            return usage.IsAvailable ? usage : null;
        }

        /// <summary>取 JSON 对象里的子对象（不存在 / 类型不对时返回 null）。</summary>
        private static Dictionary<string, object> ReadDictionary(Dictionary<string, object> node, string key)
        {
            object value;

            if (node == null || string.IsNullOrEmpty(key) || !node.TryGetValue(key, out value))
            {
                return null;
            }

            return value as Dictionary<string, object>;
        }

        /// <summary>取 JSON 对象里的整数值（缺失 / 非数字时返回 0）。</summary>
        private static int ReadInt(Dictionary<string, object> node, string key)
        {
            object value;

            if (node == null || string.IsNullOrEmpty(key) || !node.TryGetValue(key, out value) || value == null)
            {
                return 0;
            }

            try
            {
                return Convert.ToInt32(value, CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                // 个别接口会把数字写成字符串 / 小数，取不到就算 0，不影响正文
                return 0;
            }
        }

        /// <summary>
        /// 记录本次用量（实例 <see cref="LastUsage"/> + 进程内累计），并通知
        /// <see cref="UsageReported"/> 的订阅者。订阅者（日志）出错不影响 AI 结果。
        /// </summary>
        private void ReportUsage(AiTokenUsage usage)
        {
            LastUsage = usage;

            AiTokenUsage sessionCopy;

            lock (UsageLock)
            {
                if (usage != null)
                {
                    SessionUsage.Add(usage);
                }

                sessionCopy = SessionUsage.Copy();
            }

            EventHandler<AiUsageEventArgs> handler = UsageReported;

            if (handler == null)
            {
                return;
            }

            string model = _options.IsClaudeCodeCli
                ? (string.IsNullOrEmpty(_options.ClaudeModel) ? "本机默认模型" : _options.ClaudeModel)
                : _options.Model;

            try
            {
                handler(this, new AiUsageEventArgs(_options.ProviderDisplayName, model, usage, sessionCopy));
            }
            catch (Exception)
            {
                // 日志 / 界面回调异常不能把正常的 AI 结果变成失败
            }
        }

        /// <summary>把文本转成 JSON 字符串字面量内容（不含首尾引号，含内部的转义）。</summary>
        public static string EscapeJson(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder(value.Length + 16);

            foreach (char c in value)
            {
                switch (c)
                {
                    case '"':
                        builder.Append("\\\"");
                        break;

                    case '\\':
                        builder.Append("\\\\");
                        break;

                    case '\r':
                        builder.Append("\\r");
                        break;

                    case '\n':
                        builder.Append("\\n");
                        break;

                    case '\t':
                        builder.Append("\\t");
                        break;

                    case '\b':
                        builder.Append("\\b");
                        break;

                    case '\f':
                        builder.Append("\\f");
                        break;

                    default:
                        if (c < ' ')
                        {
                            builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            builder.Append(c);
                        }

                        break;
                }
            }

            return builder.ToString();
        }

        /// <summary>截断过长的响应文本，便于放进日志与异常信息。</summary>
        private static string Shorten(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return "（空）";
            }

            string singleLine = text.Replace("\r", " ").Replace("\n", " ").Trim();

            return singleLine.Length <= 300 ? singleLine : singleLine.Substring(0, 300) + "...";
        }
    }
}
