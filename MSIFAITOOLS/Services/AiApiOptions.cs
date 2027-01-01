using System;
using System.Configuration;
using System.Globalization;

namespace MSIFAITOOLS.Services
{
    /// <summary>
    /// AI 的连接配置：<b>调用方式</b>
    /// （云端 OpenAI 兼容接口 / Cloudflare AI Gateway（Workers AI）/ 本机 Claude Code CLI）+ 各自的参数。
    /// 取值优先级：环境变量 → AI 设置画面保存的用户配置（%APPDATA%\MSIFAITOOLS\ai-settings.json）
    /// → App.config 的 appSettings → 内置默认值；
    /// 密钥为空且接口地址正是该提供方的内置地址时，再兜底用内置密钥
    /// （ModelArts → <see cref="DefaultApiKey"/>，Cloudflare → <see cref="CloudflareDefaultApiToken"/>）。
    /// </summary>
    internal sealed class AiApiOptions
    {
        /// <summary>默认接口地址（OpenAI Compatible）。</summary>
        public const string DefaultBaseUrl = "https://api-ap-southeast-1.modelarts-maas.com/v2";

        /// <summary>
        /// 内置测试密钥（ModelArts 试用期的测试 Key，不是个人密钥）。
        /// <para>
        /// 发布包默认会把 exe.config 的 AiApiKey 清空（Publish-Signed.ps1 的 -SecretMode BlankAiKey），
        /// 清空之后【AI 设置】画面是空的、【AI 分析】直接报「未配置 AI 密钥」。
        /// 所以这里做一层兜底：<b>只有「密钥为空」且「接口地址 = <see cref="DefaultBaseUrl"/>」时才用这个 Key</b>，
        /// 把接口地址改成任何别的值（OpenAI 官方 / DeepSeek / 本地 Ollama …）就不会带上它。
        /// </para>
        /// </summary>
        public const string DefaultApiKey =
            "RG1wlfD1ixUC0DOfX4HJw7KHc_orZYD7_KJw2gxoVjBtAVWCGSKN1JwBcKHYsf-BR2FzDtlMgTiyOVFA4rPCKQ";

        /// <summary>默认模型。</summary>
        public const string DefaultModel = "deepseek-v4.1-flash-1017";

        /// <summary>默认请求超时（秒）。</summary>
        public const int DefaultTimeoutSeconds = 180;

        /// <summary>App.config 中的接口地址键名。</summary>
        public const string BaseUrlSettingKey = "AiBaseUrl";

        /// <summary>App.config 中的密钥键名。</summary>
        public const string ApiKeySettingKey = "AiApiKey";

        /// <summary>App.config 中的模型键名。</summary>
        public const string ModelSettingKey = "AiModel";

        /// <summary>App.config 中的超时键名。</summary>
        public const string TimeoutSettingKey = "AiTimeoutSeconds";

        /// <summary>
        /// 单次回复的最大 token 数（请求体的 <c>max_tokens</c>）。
        /// <b>为什么显式给</b>：不给时由接口默认值决定，有的网关默认很小，长回答被静默截断，
        /// 调用方还以为是模型只说了这么多（现在会检查 <c>finish_reason = length</c> 并提示）。
        /// 值 ≤ 0 = 不发送该字段（由接口默认决定）。
        /// </summary>
        public const int DefaultMaxTokens = 4096;

        /// <summary>App.config 中的最大 token 键名。</summary>
        public const string MaxTokensSettingKey = "AiMaxTokens";

        /// <summary>环境变量名：最大 token 数（优先于 App.config）。</summary>
        public const string MaxTokensEnvironmentKey = "MSIF_AI_MAX_TOKENS";

        /// <summary>
        /// App.config 中的「密钥为空时是否允许用内置测试密钥兜底」开关键名。
        /// <para>
        /// 留空 / true = 允许（保持既有行为，内部同事的发布包照旧能用）；
        /// 写成 false / 0 / no / off = 禁止，此时密钥为空就真的报「未配置 AI 密钥」。
        /// 发布脚本 <c>Tools\Publish-Signed.ps1 -NoBuiltInKey</c> 会把它写成 false；
        /// 对外分发（客户 / 演示 / 公司外）应当一律带上那个开关 —— 内置 Key 是
        /// ModelArts 试用期的测试 Key，共享它会消耗他人额度、也可能违反云厂商的试用条款。
        /// </para>
        /// </summary>
        public const string BuiltInKeySwitchSettingKey = "AiUseBuiltInTestKey";

        /// <summary>覆盖上述开关的环境变量（优先级高于 App.config）。</summary>
        public const string BuiltInKeySwitchEnvironmentKey = "MSIF_AI_ALLOW_BUILT_IN_KEY";

        /// <summary>调用方式：云端 OpenAI 兼容接口（默认）。</summary>
        public const string ProviderCompatibleApi = "api";

        /// <summary>调用方式：本机 Claude Code CLI（claude -p）。</summary>
        public const string ProviderClaudeCodeCli = "claude-cli";

        /// <summary>
        /// 调用方式：Cloudflare AI Gateway（Workers AI）。
        /// <para>两套端点按密钥类型自动选（见构造函数末尾的改写）：</para>
        /// <list type="bullet">
        ///   <item><b>cfut_ 开头的令牌</b>（AI Gateway 的 Authenticated Gateway 令牌，只有 AI Gateway 权限）：
        ///         走网关统一入口 <c>https://gateway.ai.cloudflare.com/v1/{账号}/{网关}</c>，
        ///         认证头 <c>cf-aig-authorization: Bearer cfut_…</c>，请求体是「步骤数组」
        ///         （<c>provider: compat</c> + <c>endpoint: chat/completions</c>），模型名带 <c>workers-ai/</c> 前缀；</item>
        ///   <item><b>普通 Cloudflare API 令牌</b>（Account › Workers AI › Read 权限）：
        ///         走账号级 REST <c>https://api.cloudflare.com/client/v4/accounts/{账号}/ai/v1</c>，
        ///         认证头 <c>Authorization: Bearer …</c>，模型名 <c>@cf/…</c>，再加
        ///         <c>cf-aig-gateway-id</c> 让请求走指定的 AI Gateway。
        ///         只有 AI Gateway 权限的令牌打这个端点会返回 <b>401 / 10000</b>。</item>
        /// </list>
        /// </summary>
        public const string ProviderCloudflare = "cloudflare";

        /// <summary>Cloudflare AI Gateway 的「Authenticated Gateway」令牌前缀（只有 AI Gateway 权限）。</summary>
        public const string CloudflareGatewayTokenPrefix = "cfut_";

        /// <summary>Cloudflare AI Gateway 的网关域名（网关令牌 + <c>cf-aig-authorization</c> 只在这个域名上有效）。</summary>
        public const string CloudflareGatewayHost = "gateway.ai.cloudflare.com";

        /// <summary>Cloudflare 账号级 REST 端点所在的域名（需要 Workers AI 权限的 API 令牌 + <c>Authorization</c>）。</summary>
        public const string CloudflareApiHost = "api.cloudflare.com";

        /// <summary>Cloudflare 账号 ID（Workers AI / AI Gateway 用）。</summary>
        public const string CloudflareDefaultAccountId = "93e7c53472217a95ee138805f98decc1";

        /// <summary>
        /// Cloudflare 的 OpenAI 兼容基础地址（账号取自 <see cref="CloudflareDefaultAccountId"/>）。
        /// 资料里给的 <c>…/ai/run</c> 会在 <see cref="NormalizeCloudflareBaseUrl"/> 里整理成 <c>…/ai/v1</c>。
        /// </summary>
        public const string CloudflareDefaultBaseUrl =
            "https://api.cloudflare.com/client/v4/accounts/" + CloudflareDefaultAccountId + "/ai/v1";

        /// <summary>Cloudflare AI Gateway 的默认网关 ID（作为 cf-aig-gateway-id 发送）。</summary>
        public const string CloudflareDefaultGatewayId = "lixil-living-bom-extract-ai-gateway";

        /// <summary>
        /// 内置的 Cloudflare 网关统一入口地址：
        /// <c>https://gateway.ai.cloudflare.com/v1/{账号}/{默认网关}</c>（<c>cfut_</c> 令牌实际走的地址）。
        /// </summary>
        public static string CloudflareDefaultGatewayBaseUrl
        {
            get
            {
                return BuildCloudflareGatewayBaseUrl(CloudflareDefaultAccountId, CloudflareDefaultGatewayId);
            }
        }

        /// <summary>Cloudflare 侧的默认模型（Workers AI 目录里的 DeepSeek）。</summary>
        public const string CloudflareDefaultModel = "workers-ai/@cf/deepseek-ai/deepseek-v4.1-flash-1017";

        /// <summary>
        /// Cloudflare 统一令牌（<c>cfut_</c> 开头，AI Gateway 统一计费用）。
        /// 和 <see cref="DefaultApiKey"/> 一样只在「密钥为空 + 地址 = <see cref="CloudflareDefaultBaseUrl"/>」时兜底，
        /// 同样受 <see cref="BuiltInKeySwitchSettingKey"/>（发布脚本 -NoBuiltInKey）控制。
        /// </summary>
        public const string CloudflareDefaultApiToken =
            "cfut_RolKEKDj44uJ2qiFf08MtO0Eqk3Rlf4zKngbeJlg37596641";

        /// <summary>App.config 中的「调用方式」键名（api / cloudflare / claude-cli）。</summary>
        public const string ProviderSettingKey = "AiProvider";

        /// <summary>App.config 中的「Cloudflare 网关 ID」键名（作为 cf-aig-gateway-id 请求头发送）。</summary>
        public const string GatewayIdSettingKey = "AiGatewayId";

        /// <summary>覆盖 Cloudflare 网关 ID 的环境变量。</summary>
        public const string GatewayIdEnvironmentKey = "MSIF_AI_GATEWAY_ID";

        /// <summary>App.config 中的「本机 Claude Code 路径」键名。</summary>
        public const string ClaudeCliPathSettingKey = "ClaudeCliPath";

        /// <summary>App.config 中的「本机 Claude Code 模型」键名（留空 = 用本机默认模型）。</summary>
        public const string ClaudeModelSettingKey = "ClaudeModel";

        /// <summary>App.config 中的「本机 Claude Code 追加环境变量」键名（KEY=VALUE;…）。</summary>
        public const string ClaudeCliEnvironmentSettingKey = "ClaudeCliEnvironment";

        /// <summary>覆盖调用方式的环境变量。</summary>
        public const string ProviderEnvironmentKey = "MSIF_AI_PROVIDER";

        /// <summary>覆盖本机 Claude Code 路径的环境变量。</summary>
        public const string ClaudeCliPathEnvironmentKey = "MSIF_CLAUDE_CLI_PATH";

        /// <summary>覆盖本机 Claude Code 模型的环境变量。</summary>
        public const string ClaudeModelEnvironmentKey = "MSIF_CLAUDE_MODEL";

        /// <summary>覆盖本机 Claude Code 追加环境变量的环境变量。</summary>
        public const string ClaudeCliEnvironmentEnvironmentKey = "MSIF_CLAUDE_CLI_ENV";


        /// <summary>覆盖接口地址的环境变量。</summary>
        public const string BaseUrlEnvironmentKey = "MSIF_AI_BASE_URL";

        /// <summary>覆盖密钥的环境变量（优先级最高，便于临时替换密钥）。</summary>
        public const string ApiKeyEnvironmentKey = "MSIF_AI_API_KEY";

        /// <summary>覆盖模型的环境变量。</summary>
        public const string ModelEnvironmentKey = "MSIF_AI_MODEL";

        /// <summary>配置来源：环境变量。</summary>
        public const string SourceEnvironment = "环境变量";

        /// <summary>配置来源：AI 设置画面保存的用户配置。</summary>
        public const string SourceUserSettings = "AI 设置画面";

        /// <summary>配置来源：App.config。</summary>
        public const string SourceAppConfig = "App.config";

        /// <summary>配置来源：内置默认值。</summary>
        public const string SourceDefault = "内置默认值";

        public AiApiOptions(string baseUrl, string apiKey, string model, int timeoutSeconds,
            string source = SourceDefault)
            : this(baseUrl, apiKey, model, timeoutSeconds, source, null, null, null, null, null)
        {
        }

        public AiApiOptions(string baseUrl, string apiKey, string model, int timeoutSeconds,
            string source, string provider, string claudeCliPath, string claudeModel,
            string claudeCliEnvironment)
            : this(baseUrl, apiKey, model, timeoutSeconds, source, provider, claudeCliPath, claudeModel,
                claudeCliEnvironment, null)
        {
        }

        /// <param name="gatewayId">
        /// Cloudflare 的网关 ID（作为 <c>cf-aig-gateway-id</c> 发送；留空时：Cloudflare + 内置地址 →
        /// <see cref="CloudflareDefaultGatewayId"/>，其它情况为空 = 不加这个头）。
        /// </param>
        public AiApiOptions(string baseUrl, string apiKey, string model, int timeoutSeconds,
            string source, string provider, string claudeCliPath, string claudeModel,
            string claudeCliEnvironment, string gatewayId)
        {
            Provider = NormalizeProvider(provider);

            // Cloudflare 的「接口地址」可能是资料里给的 …/ai/run，也可能是 …/ai/v1；
            // 这里统一整理成 OpenAI 兼容的基础地址（见 NormalizeCloudflareBaseUrl）。
            BaseUrl = IsCloudflare
                ? NormalizeCloudflareBaseUrl(baseUrl)
                : (string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl.Trim());
            ApiKey = string.IsNullOrWhiteSpace(apiKey) ? string.Empty : apiKey.Trim();

            // Cloudflare 模式下密钥还是另一方的内置密钥（内置的 ModelArts 测试 Key，通常是切换
            // 调用方式时旧值没被替换就保存了）→ 换成内置的 Cloudflare 网关令牌，否则会被当成
            // Cloudflare API 令牌打到 …/ai/v1，返回 401 / 10000。
            // 反方向（云端接口模式拿到 cfut_ 令牌）不自动换成 ModelArts 测试 Key：那会把内置
            // 测试 Key 带到用户自填的第三方接口地址上。那种情况在 TryApplyBuiltInApiKey 里按
            // 「未配置」处理（只在地址是内置地址时才兜底），设置画面保存前也会拦住。
            // 和内置密钥兜底一样，受「是否允许内置密钥」开关约束（发布脚本 -NoBuiltInKey）。
            if (IsCloudflare && IsForeignBuiltInApiKey(ApiKey, Provider) && IsBuiltInKeyAllowed())
            {
                ApiKey = CloudflareDefaultApiToken;
            }

            Model = string.IsNullOrWhiteSpace(model)
                ? (IsCloudflare ? CloudflareDefaultModel : DefaultModel)
                : model.Trim();
            TimeoutSeconds = timeoutSeconds <= 0 ? DefaultTimeoutSeconds : timeoutSeconds;
            MaxTokens = ResolveMaxTokens();
            ConfigurationSource = string.IsNullOrWhiteSpace(source) ? SourceDefault : source;
            ClaudeCliPath = string.IsNullOrWhiteSpace(claudeCliPath) ? string.Empty : claudeCliPath.Trim();
            ClaudeModel = string.IsNullOrWhiteSpace(claudeModel) ? string.Empty : claudeModel.Trim();
            ClaudeCliEnvironment = string.IsNullOrWhiteSpace(claudeCliEnvironment)
                ? string.Empty
                : claudeCliEnvironment.Trim();
            GatewayId = ResolveGatewayId(gatewayId);

            // cfut_ 开头的是 AI Gateway 的 Authenticated Gateway 令牌（只有 AI Gateway 权限）：
            // 它只在网关统一入口（gateway.ai.cloudflare.com/v1/{账号}/{网关}）+ cf-aig-authorization 下有效；
            // 直接打到账号级 REST（api.cloudflare.com/…/ai/v1）会被判成没有 Workers AI 权限 → 401 / 10000。
            // 所以只要密钥是 cfut_ 开头、地址又是账号级 REST，就自动换成网关地址（用户看到的输入不用改）。
            if (IsCloudflare && IsCloudflareGatewayToken(ApiKey) && !IsCloudflareGatewayHost(BaseUrl))
            {
                string account = ParseCloudflareAccountId(BaseUrl);
                string gateway = GatewayId.Length > 0
                    ? GatewayId
                    : (string.Equals(account, CloudflareDefaultAccountId, StringComparison.OrdinalIgnoreCase)
                        ? CloudflareDefaultGatewayId
                        : string.Empty);

                BaseUrl = BuildCloudflareGatewayBaseUrl(account, gateway);
            }
        }

        /// <summary>这个密钥是不是 Cloudflare AI Gateway 的 Authenticated Gateway 令牌（<c>cfut_</c> 开头）。</summary>
        public static bool IsCloudflareGatewayToken(string apiKey)
        {
            return !string.IsNullOrWhiteSpace(apiKey) &&
                apiKey.Trim().StartsWith(CloudflareGatewayTokenPrefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 这个密钥是不是「另一个调用方式的内置密钥」：
        /// 调用方式选 Cloudflare 但密钥还是内置的 ModelArts 测试 Key（<see cref="DefaultApiKey"/>），
        /// 或调用方式选云端接口但密钥还是内置的 Cloudflare 网关令牌（<see cref="CloudflareDefaultApiToken"/>）。
        /// <para>
        /// 典型来源：【AI 设置】里切换调用方式时，密钥框里原来的内置密钥没被替换就被保存了。
        /// 这样的密钥打到当前端点必然 401（Cloudflare 会返回 401 / 10000），所以各处都当「没填」处理。
        /// </para>
        /// </summary>
        public static bool IsForeignBuiltInApiKey(string apiKey, string provider)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                return false;
            }

            string text = apiKey.Trim();
            string normalizedProvider = NormalizeProvider(provider);

            if (string.Equals(normalizedProvider, ProviderCloudflare, StringComparison.Ordinal))
            {
                return string.Equals(text, DefaultApiKey, StringComparison.Ordinal);
            }

            if (string.Equals(normalizedProvider, ProviderCompatibleApi, StringComparison.Ordinal))
            {
                return string.Equals(text, CloudflareDefaultApiToken, StringComparison.Ordinal);
            }

            return false;
        }

        /// <summary>这个地址是不是 Cloudflare 的网关域名（<c>gateway.ai.cloudflare.com</c>）。</summary>
        public static bool IsCloudflareGatewayHost(string baseUrl)
        {
            return (baseUrl ?? string.Empty).IndexOf(CloudflareGatewayHost, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>从 <c>…/accounts/{账号}/…</c> 里取出账号 ID（取不到时用 <see cref="CloudflareDefaultAccountId"/>）。</summary>
        public static string ParseCloudflareAccountId(string baseUrl)
        {
            string text = baseUrl ?? string.Empty;
            const string marker = "/accounts/";
            int index = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);

            if (index < 0)
            {
                return CloudflareDefaultAccountId;
            }

            int start = index + marker.Length;
            int end = text.IndexOf('/', start);
            string account = (end < 0 ? text.Substring(start) : text.Substring(start, end - start)).Trim();

            return account.Length == 0 ? CloudflareDefaultAccountId : account;
        }

        /// <summary>
        /// 拼出 Cloudflare AI Gateway 的统一入口地址
        /// <c>https://gateway.ai.cloudflare.com/v1/{账号}/{网关}</c>（网关 ID 为空时用账号的 <c>default</c> 网关）。
        /// <para>
        /// 请求体是「步骤数组」（<c>provider</c> / <c>endpoint</c> / <c>query</c>，见
        /// <see cref="ChatCompletionClient"/> 的请求体拼装），和 ai-gateway-provider 的
        /// <c>createAiGateway(createUnified(...))</c> 发出的请求一致（实测可用的写法）。
        /// </para>
        /// </summary>
        public static string BuildCloudflareGatewayBaseUrl(string accountId, string gatewayId)
        {
            string account = string.IsNullOrWhiteSpace(accountId) ? CloudflareDefaultAccountId : accountId.Trim();
            string gateway = string.IsNullOrWhiteSpace(gatewayId) ? "default" : gatewayId.Trim();

            return "https://" + CloudflareGatewayHost + "/v1/" + account + "/" + gateway;
        }

        /// <summary>
        /// 从网关地址里取出账号 ID 与网关 ID（例如
        /// <c>https://gateway.ai.cloudflare.com/v1/{账号}/{网关}/compat</c> → 账号 / 网关）；取不到的为 null。
        /// </summary>
        private static void ParseCloudflareGatewayPath(string url, out string accountId, out string gatewayId)
        {
            accountId = null;
            gatewayId = null;

            string text = (url ?? string.Empty).Trim();
            int scheme = text.IndexOf("://", StringComparison.Ordinal);
            string rest = scheme >= 0 ? text.Substring(scheme + 3) : text;
            int slash = rest.IndexOf('/');
            string path = slash >= 0 ? rest.Substring(slash) : string.Empty;
            string[] parts = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);

            for (int index = 0; index < parts.Length; index++)
            {
                if (!string.Equals(parts[index], "v1", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (index + 1 < parts.Length)
                {
                    accountId = parts[index + 1];
                }

                if (index + 2 < parts.Length)
                {
                    gatewayId = parts[index + 2];
                }

                return;
            }

            // 没写 /v1 的（例如 https://gateway.ai.cloudflare.com/{账号}/{网关}）按前两段取
            if (parts.Length >= 2)
            {
                accountId = parts[0];
                gatewayId = parts[1];
            }
        }

        /// <summary>
        /// 把粘进来的各种网关地址整理成统一入口地址
        /// <c>https://gateway.ai.cloudflare.com/v1/{账号}/{网关}</c>
        /// （尾部的 <c>/compat</c>、<c>/compat/chat/completions</c> 等一律去掉）。
        /// </summary>
        private static string NormalizeCloudflareGatewayUrl(string url)
        {
            string account;
            string gateway;
            ParseCloudflareGatewayPath(url, out account, out gateway);

            if (string.IsNullOrEmpty(account))
            {
                account = CloudflareDefaultAccountId;
            }

            if (string.IsNullOrEmpty(gateway))
            {
                gateway = string.Equals(account, CloudflareDefaultAccountId, StringComparison.OrdinalIgnoreCase)
                    ? CloudflareDefaultGatewayId
                    : null;
            }

            return BuildCloudflareGatewayBaseUrl(account, gateway);
        }

        /// <summary>接口基础地址（不含 /chat/completions）。</summary>
        public string BaseUrl { get; private set; }

        /// <summary>API 密钥。</summary>
        public string ApiKey { get; private set; }

        /// <summary>模型名称。</summary>
        public string Model { get; private set; }

        /// <summary>单次请求超时（秒）。</summary>
        public int TimeoutSeconds { get; private set; }

        /// <summary>单次回复的最大 token 数（请求体的 <c>max_tokens</c>；≤ 0 = 不发送该字段）。</summary>
        public int MaxTokens { get; private set; }

        /// <summary>本次配置的实际来源（环境变量 / AI 设置画面 / App.config / 内置默认值）。</summary>
        public string ConfigurationSource { get; private set; }

        /// <summary>
        /// 调用方式：<see cref="ProviderCompatibleApi"/>（云端 OpenAI 兼容接口）、
        /// <see cref="ProviderCloudflare"/>（Cloudflare AI Gateway / Workers AI）
        /// 或 <see cref="ProviderClaudeCodeCli"/>（本机 Claude Code CLI）。
        /// </summary>
        public string Provider { get; private set; }

        /// <summary>
        /// 本机 Claude Code 的可执行文件路径（claude.exe / claude.cmd）。
        /// 留空 = 按常见安装位置与 PATH 自动查找（见 <see cref="ClaudeCodeCliClient.ResolveExecutable"/>）。
        /// </summary>
        public string ClaudeCliPath { get; private set; }

        /// <summary>本机 Claude Code 的模型名（留空 = 用本机默认模型）。</summary>
        public string ClaudeModel { get; private set; }

        /// <summary>本机 Claude Code 的追加环境变量（KEY=VALUE，用 ; 分隔；可空）。</summary>
        public string ClaudeCliEnvironment { get; private set; }

        /// <summary>当前是否使用本机 Claude Code CLI。</summary>
        public bool IsClaudeCodeCli
        {
            get { return string.Equals(Provider, ProviderClaudeCodeCli, StringComparison.OrdinalIgnoreCase); }
        }

        /// <summary>当前是否使用 Cloudflare AI Gateway（Workers AI 的 OpenAI 兼容端点）。</summary>
        public bool IsCloudflare
        {
            get { return string.Equals(Provider, ProviderCloudflare, StringComparison.OrdinalIgnoreCase); }
        }

        /// <summary>
        /// Cloudflare 的网关 ID（请求头 <c>cf-aig-gateway-id</c>）。
        /// 只有 Cloudflare 模式会用到；为空 = 不加这个头（走账号的 default 网关）。
        /// </summary>
        public string GatewayId { get; private set; }

        /// <summary>日志 / 界面显示用的调用方式名称。</summary>
        public string ProviderDisplayName
        {
            get
            {
                if (IsClaudeCodeCli)
                {
                    return "本地 Claude Code CLI";
                }

                return IsCloudflare ? "Cloudflare AI Gateway（Workers AI）" : "云端接口（OpenAI 兼容）";
            }
        }

        /// <summary>
        /// 当前是否走 Cloudflare AI Gateway 的统一入口（Universal endpoint）：
        /// POST <c>https://gateway.ai.cloudflare.com/v1/{账号}/{网关}</c>，请求体是「步骤数组」
        /// （<c>[{ "provider":"compat", "endpoint":"chat/completions", "query": { … } }]</c>）。
        /// 这是 ai-gateway-provider 的 <c>createAiGateway(createUnified(...))</c> 实际发出的请求（实测可用）。
        /// </summary>
        public bool IsCloudflareGatewayUniversal
        {
            get { return IsCloudflare && IsCloudflareGatewayHost(BaseUrl); }
        }

        /// <summary>聊天补全接口的完整地址。</summary>
        public string Endpoint
        {
            get
            {
                string baseUrl = BaseUrl.TrimEnd('/');

                // Cloudflare 网关：统一入口本身不带 /chat/completions（接口写在步骤数组里）
                if (IsCloudflareGatewayUniversal)
                {
                    return baseUrl;
                }

                // 允许有人直接把完整的 …/chat/completions 粘进「接口地址」，不要重复拼一次
                return baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
                    ? baseUrl
                    : baseUrl + "/chat/completions";
            }
        }

        /// <summary>是否已配置（CLI 模式不要求 API Key；接口模式必须有密钥）。</summary>
        public bool IsConfigured
        {
            get { return IsClaudeCodeCli || ApiKey.Length > 0; }
        }

        /// <summary>
        /// 本次配置的密钥是否来自内置密钥（<see cref="DefaultApiKey"/> / <see cref="CloudflareDefaultApiToken"/>）：
        /// 即配置里没有密钥、接口地址又是该提供方的内置地址的情况。
        /// </summary>
        public bool IsBuiltInApiKey { get; private set; }

        /// <summary>内置密钥的说明文字（日志 / 【AI 设置】状态行用）。</summary>
        public string BuiltInKeyNote
        {
            get { return IsCloudflare ? "内置 Cloudflare 令牌" : "内置测试密钥"; }
        }

        /// <summary>
        /// 规范化调用方式：<c>claude-cli</c>（含 claude / claude-code / cli 等写法）→ 本机 Claude Code；
        /// <c>cloudflare</c>（含 cf / cf-aig / workers-ai 等写法）→ Cloudflare AI Gateway；
        /// 其它值一律按云端 OpenAI 兼容接口处理。
        /// </summary>
        public static string NormalizeProvider(string provider)
        {
            if (string.IsNullOrWhiteSpace(provider))
            {
                return ProviderCompatibleApi;
            }

            string text = provider.Trim();

            if (string.Equals(text, ProviderClaudeCodeCli, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "claude", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "claude-code", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "cli", StringComparison.OrdinalIgnoreCase))
            {
                return ProviderClaudeCodeCli;
            }

            if (string.Equals(text, ProviderCloudflare, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "cf", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "cf-aig", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "cloudflare-ai-gateway", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "workers-ai", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "workersai", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "cloudflare-workers-ai", StringComparison.OrdinalIgnoreCase))
            {
                return ProviderCloudflare;
            }

            return ProviderCompatibleApi;
        }

        /// <summary>
        /// 把 Cloudflare 侧的接口地址整理成 OpenAI 兼容的基础地址（<c>…/ai/v1</c>）：
        /// <list type="bullet">
        ///   <item><c>…/ai/run</c>（Workers AI 的原生 REST 端点，资料里通常给这个）→ <c>…/ai/v1</c>；</item>
        ///   <item><c>…/ai</c> → <c>…/ai/v1</c>；</item>
        ///   <item>已经带 <c>/chat/completions</c> 的去掉尾巴；</item>
        ///   <item>空值 → <see cref="CloudflareDefaultBaseUrl"/>；</item>
        ///   <item>其它（例如 <c>gateway.ai.cloudflare.com/v1/…/compat</c>）原样保留。</item>
        /// </list>
        /// </summary>
        public static string NormalizeCloudflareBaseUrl(string baseUrl)
        {
            string text = (baseUrl ?? string.Empty).Trim().TrimEnd('/');

            if (text.Length == 0)
            {
                return CloudflareDefaultBaseUrl;
            }

            if (IsCloudflareGatewayHost(text))
            {
                return NormalizeCloudflareGatewayUrl(text);
            }

            const string completionsSuffix = "/chat/completions";

            if (text.EndsWith(completionsSuffix, StringComparison.OrdinalIgnoreCase))
            {
                text = text.Substring(0, text.Length - completionsSuffix.Length).TrimEnd('/');
            }

            const string runSuffix = "/ai/run";

            if (text.EndsWith(runSuffix, StringComparison.OrdinalIgnoreCase))
            {
                return text.Substring(0, text.Length - runSuffix.Length) + "/ai/v1";
            }

            if (text.EndsWith("/ai", StringComparison.OrdinalIgnoreCase))
            {
                return text + "/v1";
            }

            return text;
        }

        /// <summary>
        /// 决定本次请求要不要带网关 ID：手工填的先；没填且是 Cloudflare + 内置地址时，
        /// 用 <see cref="CloudflareDefaultGatewayId"/>（资料里给的那个网关）。
        /// </summary>
        private string ResolveGatewayId(string gatewayId)
        {
            if (!string.IsNullOrWhiteSpace(gatewayId))
            {
                return gatewayId.Trim();
            }

            // 地址本身就是网关地址时（gateway.ai.cloudflare.com/v1/{账号}/{网关}），网关 ID 从路径里取
            if (IsCloudflare && IsCloudflareGatewayHost(BaseUrl))
            {
                string parsedAccount;
                string parsedGateway;
                ParseCloudflareGatewayPath(BaseUrl, out parsedAccount, out parsedGateway);

                if (!string.IsNullOrEmpty(parsedGateway))
                {
                    return parsedGateway;
                }
            }

            if (IsCloudflare &&
                (string.Equals(NormalizeBaseUrl(BaseUrl), NormalizeBaseUrl(CloudflareDefaultBaseUrl),
                    StringComparison.Ordinal) ||
                 string.Equals(NormalizeBaseUrl(BaseUrl), NormalizeBaseUrl(CloudflareDefaultGatewayBaseUrl),
                    StringComparison.Ordinal)))
            {
                return CloudflareDefaultGatewayId;
            }

            return string.Empty;
        }

        /// <summary>
        /// 最后一次读取 App.config 失败的原因（为空表示读取正常）。
        /// 配置系统初始化失败（例如自定义节声明冲突）时 ConfigurationManager 会抛异常，
        /// 若不把原因暴露出来，界面只能报“未配置密钥”，无法定位问题。
        /// </summary>
        public static string LastConfigurationError { get; private set; }

        /// <summary>
        /// 从环境变量、AI 设置画面保存的用户配置与 App.config 读取配置。
        /// </summary>
        public static AiApiOptions FromConfiguration()
        {
            LastConfigurationError = string.Empty;
            LastSettingsError = string.Empty;

            string settingsError;
            AiSettings userSettings = AiSettingsStore.Load(out settingsError);
            LastSettingsError = settingsError;
            string source;

            // 调用方式：api（云端接口） / cloudflare（Cloudflare AI Gateway） / claude-cli（本机 Claude Code）
            string provider = NormalizeProvider(ReadSetting(ProviderEnvironmentKey, ProviderSettingKey,
                ProviderCompatibleApi,
                userSettings == null ? null : userSettings.Provider, out source));
            string providerSource = source;
            bool cloudflare = string.Equals(provider, ProviderCloudflare, StringComparison.Ordinal);

            string baseUrl = ReadSetting(BaseUrlEnvironmentKey, BaseUrlSettingKey,
                cloudflare ? CloudflareDefaultBaseUrl : DefaultBaseUrl,
                userSettings == null ? null : userSettings.BaseUrl, out source);
            string apiKey = ReadSetting(ApiKeyEnvironmentKey, ApiKeySettingKey, string.Empty,
                userSettings == null ? null : userSettings.ApiKey, out source);
            string model = ReadSetting(ModelEnvironmentKey, ModelSettingKey,
                cloudflare ? CloudflareDefaultModel : DefaultModel,
                userSettings == null ? null : userSettings.Model, out source);
            string gatewayId = ReadSetting(GatewayIdEnvironmentKey, GatewayIdSettingKey, string.Empty,
                userSettings == null ? null : userSettings.GatewayId, out source);

            // App.config / 环境变量里留着的还是 ModelArts 的值时，切到 Cloudflare 就必须换成
            // Cloudflare 的地址与模型（否则会拿 ModelArts 的地址配上 Cloudflare 的令牌）。
            if (cloudflare)
            {
                if (string.Equals(NormalizeBaseUrl(baseUrl), NormalizeBaseUrl(DefaultBaseUrl),
                    StringComparison.Ordinal))
                {
                    baseUrl = CloudflareDefaultBaseUrl;
                }

                if (string.Equals((model ?? string.Empty).Trim(), DefaultModel,
                    StringComparison.OrdinalIgnoreCase))
                {
                    model = CloudflareDefaultModel;
                }
            }

            // 内置测试密钥兜底：发布包会把 exe.config 的 AiApiKey 清空（-SecretMode BlankAiKey），
            // 只要接口地址仍是 ModelArts v2，就自动用内置测试密钥 —— 否则【AI 设置】是空的、
            // 【AI 分析】一上来就报「未配置 AI 密钥」。换了接口地址 / 用本机 CLI 时不受影响。
            bool usesBuiltInApiKey = TryApplyBuiltInApiKey(ref apiKey, baseUrl, provider);

            string claudeCliPath = ReadSetting(ClaudeCliPathEnvironmentKey, ClaudeCliPathSettingKey,
                string.Empty,
                userSettings == null ? null : userSettings.ClaudeCliPath, out source);
            string claudeModel = ReadSetting(ClaudeModelEnvironmentKey, ClaudeModelSettingKey,
                string.Empty,
                userSettings == null ? null : userSettings.ClaudeModel, out source);
            string claudeCliEnvironment = ReadSetting(ClaudeCliEnvironmentEnvironmentKey,
                ClaudeCliEnvironmentSettingKey, string.Empty,
                userSettings == null ? null : userSettings.ClaudeCliEnvironment, out source);

            int timeoutSeconds = DefaultTimeoutSeconds;
            string timeoutText = ReadSetting("MSIF_AI_TIMEOUT_SECONDS", TimeoutSettingKey,
                DefaultTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
                userSettings == null || userSettings.TimeoutSeconds <= 0
                    ? null
                    : userSettings.TimeoutSeconds.ToString(CultureInfo.InvariantCulture),
                out source);

            int parsedTimeout;

            if (!string.IsNullOrWhiteSpace(timeoutText) &&
                int.TryParse(timeoutText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out parsedTimeout) && parsedTimeout > 0)
            {
                timeoutSeconds = parsedTimeout;
            }

            AiApiOptions options = new AiApiOptions(baseUrl, apiKey, model, timeoutSeconds, providerSource,
                provider, claudeCliPath, claudeModel, claudeCliEnvironment, gatewayId);
            options.IsBuiltInApiKey = usesBuiltInApiKey;

            return options;
        }

        /// <summary>
        /// 密钥为空、且接口地址正是该提供方的内置地址时，用内置密钥兜底：
        /// ModelArts → <see cref="DefaultApiKey"/>；Cloudflare → <see cref="CloudflareDefaultApiToken"/>。
        /// 用本机 Claude Code CLI 时不补（那本来就不需要 Key）。
        /// 开关 <see cref="BuiltInKeySwitchSettingKey"/>（发布脚本 -NoBuiltInKey）为 false 时也不补。
        /// </summary>
        /// <returns>是否使用了内置密钥。</returns>
        private static bool TryApplyBuiltInApiKey(ref string apiKey, string baseUrl, string provider)
        {
            string normalizedProvider = NormalizeProvider(provider);

            // 切换调用方式时旧的内置密钥可能残留在用户配置里
            // （典型：Provider=cloudflare，密钥却还是内置的 ModelArts 测试 Key → 401 / 10000）。
            // 这种“串台”的内置密钥按未配置处理，走下面的内置密钥兜底。
            if (IsForeignBuiltInApiKey(apiKey, normalizedProvider))
            {
                apiKey = string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                return false;
            }

            // 对外发布的分发包会把这条兜底关掉（AiUseBuiltInTestKey=false）：
            // 内置 Key 是共用的试用 Key，随包流出会被所有人一起用掉 / 被提取滥用。
            if (!IsBuiltInKeyAllowed())
            {
                return false;
            }

            string normalizedBaseUrl = string.Equals(normalizedProvider, ProviderCloudflare, StringComparison.Ordinal)
                ? NormalizeBaseUrl(NormalizeCloudflareBaseUrl(baseUrl))
                : NormalizeBaseUrl(baseUrl);

            if (string.Equals(normalizedProvider, ProviderCloudflare, StringComparison.Ordinal))
            {
                // 内置端点有两个写法：账号级 REST（…/ai/v1）和网关 /compat（cfut_ 令牌实际走的地址）。
                if (!string.Equals(normalizedBaseUrl, NormalizeBaseUrl(CloudflareDefaultBaseUrl),
                        StringComparison.Ordinal) &&
                    !string.Equals(normalizedBaseUrl, NormalizeBaseUrl(CloudflareDefaultGatewayBaseUrl),
                        StringComparison.Ordinal))
                {
                    return false;
                }

                apiKey = CloudflareDefaultApiToken;
                return true;
            }

            if (!string.Equals(normalizedProvider, ProviderCompatibleApi, StringComparison.Ordinal))
            {
                return false;
            }

            if (!string.Equals(normalizedBaseUrl, NormalizeBaseUrl(DefaultBaseUrl),
                StringComparison.Ordinal))
            {
                return false;
            }

            apiKey = DefaultApiKey;
            return true;
        }

        /// <summary>
        /// 是否允许「密钥为空时用内置测试密钥兜底」。
        /// 取值顺序：环境变量 <see cref="BuiltInKeySwitchEnvironmentKey"/> → App.config 的
        /// <see cref="BuiltInKeySwitchSettingKey"/> → 默认允许（未配置时保持既有行为）。
        /// 只有明确写成 false / 0 / no / off 才算禁止。
        /// </summary>
        public static bool IsBuiltInKeyAllowed()
        {
            string value = Environment.GetEnvironmentVariable(BuiltInKeySwitchEnvironmentKey);

            if (string.IsNullOrWhiteSpace(value))
            {
                value = ReadAppSetting(BuiltInKeySwitchSettingKey);
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                return true;
            }

            string text = value.Trim();

            return !(string.Equals(text, "false", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(text, "0", StringComparison.Ordinal) ||
                     string.Equals(text, "no", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(text, "off", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>接口地址比对用：去首尾空白、去末尾的 /、忽略大小写。</summary>
        private static string NormalizeBaseUrl(string baseUrl)
        {
            return (baseUrl ?? string.Empty).Trim().TrimEnd('/').ToLowerInvariant();
        }

        /// <summary>用户配置文件读取失败的原因（为空表示正常或文件不存在）。</summary>
        public static string LastSettingsError { get; private set; }

        /// <summary>日志用的配置摘要（不输出完整密钥）。</summary>
        public string Describe()
        {
            if (IsClaudeCodeCli)
            {
                return string.Format("调用方式 {0}，路径 {1}，模型 {2}（来源：{3}）",
                    ProviderDisplayName,
                    ClaudeCliPath.Length == 0 ? "自动查找" : ClaudeCliPath,
                    ClaudeModel.Length == 0 ? "本机默认" : ClaudeModel,
                    ConfigurationSource);
            }

            string keyNote = IsBuiltInApiKey ? "，" + BuiltInKeyNote : string.Empty;

            if (IsCloudflare)
            {
                return string.Format("接口 {0}（网关 {1}），模型 {2}，密钥 {3}（来源：{4}{5}）",
                    BaseUrl,
                    GatewayId.Length == 0 ? "default" : GatewayId,
                    Model, MaskApiKey(), ConfigurationSource, keyNote);
            }

            return string.Format("接口 {0}，模型 {1}，密钥 {2}（来源：{3}{4}）", BaseUrl, Model,
                MaskApiKey(), ConfigurationSource, keyNote);
        }

        private string MaskApiKey()
        {
            if (ApiKey.Length == 0)
            {
                return "未配置";
            }

            if (ApiKey.Length <= 8)
            {
                return "********";
            }

            return ApiKey.Substring(0, 4) + "****" + ApiKey.Substring(ApiKey.Length - 4);
        }

        /// <summary>
        /// 按“环境变量 → 用户设置文件 → App.config → 默认值”的顺序取值，并记录实际来源。
        /// </summary>
        private static string ReadSetting(string environmentKey, string settingKey, string defaultValue,
            string userSettingValue, out string source)
        {
            string value = Environment.GetEnvironmentVariable(environmentKey);

            if (!string.IsNullOrWhiteSpace(value))
            {
                source = SourceEnvironment;
                return value.Trim();
            }

            if (!string.IsNullOrWhiteSpace(userSettingValue))
            {
                source = SourceUserSettings;
                return userSettingValue.Trim();
            }

            value = ReadAppSetting(settingKey);

            if (!string.IsNullOrWhiteSpace(value))
            {
                source = SourceAppConfig;
                return value.Trim();
            }

            source = SourceDefault;
            return defaultValue;
        }

        /// <summary>
        /// 读「单次回复最大 token 数」：环境变量 <c>MSIF_AI_MAX_TOKENS</c> → App.config <c>AiMaxTokens</c>
        /// → <see cref="DefaultMaxTokens"/>。写 0 或负数 = 不发送 <c>max_tokens</c>（交给接口默认）。
        /// 解析不出来时用默认值（不因为一个写错的配置就让调用失败）。
        /// </summary>
        private static int ResolveMaxTokens()
        {
            string value = Environment.GetEnvironmentVariable(MaxTokensEnvironmentKey);

            if (string.IsNullOrWhiteSpace(value))
            {
                value = ReadAppSetting(MaxTokensSettingKey);
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                return DefaultMaxTokens;
            }

            int parsed;

            if (int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
            {
                return parsed;
            }

            return DefaultMaxTokens;
        }

        private static string ReadAppSetting(string key)
        {
            try
            {
                return ConfigurationManager.AppSettings[key];
            }
            catch (Exception ex)
            {
                // 配置文件损坏 / 配置节声明冲突时不影响程序启动，退化为内置默认值，
                // 但记录原因供界面提示（否则会表现为“密钥已填写却提示未配置”）。
                LastConfigurationError = ex.Message;
                return null;
            }
        }
    }
}
