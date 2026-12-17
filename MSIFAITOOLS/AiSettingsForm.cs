using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using MSIFAITOOLS.Services;

namespace MSIFAITOOLS
{
    /// <summary>
    /// AI 设置的独立画面：<b>调用方式</b>
    /// （云端 OpenAI 兼容接口 / Cloudflare AI Gateway（Workers AI）/ 本机 Claude Code CLI）、
    /// 服务端点（下拉）、模型（下拉 + 可手工输入）、API Key、超时；Cloudflare 时多一个「网关 ID」。
    /// 选择本机 Claude Code 时<b>不需要填 claude 路径</b>：默认「自动查找」（先 PATH，再常见安装位置），
    /// 只有装在非常规位置时才勾掉自动、手工指定。
    /// 保存到 %APPDATA%\MSIFAITOOLS\ai-settings.json，保存后立即生效（无需重启程序）。
    /// </summary>
    public partial class AiSettingsForm : Form
    {
        /// <summary>测试连接时使用的最大超时（秒），避免界面长时间等待。</summary>
        private const int TestTimeoutSeconds = 30;

        /// <summary>模型下拉列表的常用预设（第一项 = 默认模型，也允许手工输入其它名称）。</summary>
        private static readonly string[] ModelPresets =
        {
            "deepseek-v4.1-flash-1017",
            AiApiOptions.CloudflareDefaultModel,
            "deepseek-v4-flash",
            "deepseek-v3",
            "deepseek-r1",
            "qwen2.5-72b-instruct",
            "gpt-4o-mini"
        };

        /// <summary>调用方式下拉列表的预设。</summary>
        private static readonly ProviderPreset[] ProviderPresets =
        {
            new ProviderPreset("云端接口（OpenAI 兼容）", AiApiOptions.ProviderCompatibleApi),
            new ProviderPreset("Cloudflare AI Gateway（Workers AI）", AiApiOptions.ProviderCloudflare),
            new ProviderPreset("本地 Claude Code CLI", AiApiOptions.ProviderClaudeCodeCli)
        };

        /// <summary>服务端点下拉列表的预设（最后一项为“自定义”）。</summary>
        private static readonly EndpointPreset[] EndpointPresets =
        {
            new EndpointPreset("ModelArts 新加坡（ap-southeast-1）", AiApiOptions.DefaultBaseUrl),
            new EndpointPreset("Cloudflare AI Gateway（Workers AI）", AiApiOptions.CloudflareDefaultBaseUrl),
            new EndpointPreset("Cloudflare AI Gateway（网关）",
                AiApiOptions.BuildCloudflareGatewayBaseUrl(AiApiOptions.CloudflareDefaultAccountId,
                    AiApiOptions.CloudflareDefaultGatewayId)),
            new EndpointPreset("OpenAI 官方", "https://api.openai.com/v1"),
            new EndpointPreset("DeepSeek 官方", "https://api.deepseek.com/v1"),
            new EndpointPreset("本地 Ollama", "http://localhost:11434/v1"),
            new EndpointPreset("自定义（手动填写）", string.Empty)
        };

        /// <summary>加载配置期间抑制下拉框事件，避免覆盖已保存的接口地址。</summary>
        private bool _loading;

        /// <summary>正在执行“测试连接”（此时锁定输入与关闭）。</summary>
        private bool _busy;

        // ───────────── 标签列自适应排版（日语标题比中文长，见 LayoutLabeledInputs） ─────────────

        /// <summary>
        /// 标签列右边界到输入列左边界的最小留白（设计器里“4 字标签 + 34 像素”，
        /// 日语时按实际文字宽收紧到这个值；高 DPI / 大字体时跟着缩放）。
        /// </summary>
        private const int LabelInputGap = 12;

        /// <summary>「网关 ID」标签与输入框之间的留白（设计器里 300 - (232 + 54) = 14）。</summary>
        private const int GatewayInputGap = 14;

        /// <summary>标签 ↔ 它右边的输入控件（左侧标题列 + 右侧输入列，共用一个左边界）。</summary>
        private LabeledInput[] _labeledInputs;

        /// <summary>当前已经应用到「输入列」的右移量（语言来回切换时按增量挪，避免越挪越右）。</summary>
        private int _inputColumnShift;

        /// <summary>「网关 ID」文本框的右边界（第一次排版时记下，之后一直贴住它）。</summary>
        private int _gatewayRight;

        // ───────────── 「调用方式」说明行自动换行（见 LayoutProviderNote） ─────────────

        /// <summary>「调用方式」分组框下面的控件（说明行变高时这些控件整体下移）。</summary>
        private Control[] _providerNoteFollowers;

        /// <summary>上面这些控件的设计器基线 Top（第一次排版时记下）。</summary>
        private int[] _providerNoteFollowerTops;

        /// <summary>说明行的设计器基线高度。</summary>
        private int _providerNoteBaseHeight;

        /// <summary>「调用方式」分组框的设计器基线高度。</summary>
        private int _providerNoteBaseGroupHeight;

        /// <summary>窗口客户区的设计器基线高度。</summary>
        private int _providerNoteBaseClientHeight;

        /// <summary>当前已经加给说明行的高度（语言来回切换时按增量增减，不会越撑越高）。</summary>
        private int _providerNoteExtra;

        /// <summary>说明行基线是否已经记过（DPI 缩放完成后的第一次排版时记）。</summary>
        private bool _providerNoteBaselineReady;

        public AiSettingsForm()
        {
            _loading = true;
            InitializeComponent();
            _loading = false;

            // 按钮 / 标签等文字的中日切换（见 Services\UiLocalization.cs）
            UiLocalization.Attach(this);

            // 标签列自适应排版：要在 UiLocalization.Attach 之后挂，
            // 这样切换语言时先刷新文字，再按新文字的宽度重排
            InitializeLabeledInputs();
            UiText.LanguageChanged += UiText_LanguageChanged;

            UiLocalization.SetText(lblSettingsPath, "保存位置：" + AiSettingsStore.SettingsFilePath);
            LoadCurrentSettings();
        }

        /// <summary>建好「左标题 + 右输入框」的配对表（顺序与画面上从上到下的顺序一致）。</summary>
        private void InitializeLabeledInputs()
        {
            _labeledInputs = new LabeledInput[]
            {
                // 下拉框保持原宽：右边没有别的控件，收窄了日语预设名（ModelArts シンガポール…）会被截断
                new LabeledInput(lblProvider, cboProvider, true),
                new LabeledInput(lblEndpointPreset, cboEndpointPreset, true),
                new LabeledInput(lblBaseUrl, txtBaseUrl, false),
                new LabeledInput(lblModel, cboModel, true),
                new LabeledInput(lblApiKey, txtApiKey, false),
                new LabeledInput(lblTimeout, numTimeout, true),
                new LabeledInput(lblClaudePath, txtClaudePath, false),
                new LabeledInput(lblClaudeModel, txtClaudeModel, false),
                new LabeledInput(lblClaudeEnv, txtClaudeEnv, false)
            };
        }

        /// <summary>界面语言切换了：UiLocalization 已把文字刷成新语言，这里按新文字重排标签列。</summary>
        private void UiText_LanguageChanged(object sender, EventArgs e)
        {
            LayoutLabeledInputs();
        }

        /// <summary>
        /// 窗口首次显示前（此时 DPI 缩放已完成）按当前语言排一次：
        /// 日语标题比中文长，不能等用户看见再挪。
        /// </summary>
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            LayoutLabeledInputs();
        }

        /// <summary>窗口关闭时解除语言切换的挂接（与 PdfPreviewForm 同一做法）。</summary>
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            UiText.LanguageChanged -= UiText_LanguageChanged;

            base.OnFormClosed(e);
        }

        /// <summary>
        /// 按<b>当前语言的实际文字宽</b>重排「左标题 + 右输入框」两列，避免日语标题被输入框盖住。
        /// <para>
        /// 设计器里的坐标是按<b>中文</b>最短的写法定的（标签宽 60 上下、输入列从 x=110 开始），
        /// 而日语标题明显更长（サービスエンドポイント / タイムアウト（秒） / claude のパス（任意））。
        /// 标签是 <c>AutoSize</c>，一换语言就向右长；输入框在 z-order 上又排在标签前面，
        /// 于是标题后半截被右边文本框 / 下拉框整块盖掉。这里：
        /// </para>
        /// <list type="number">
        /// <item>量出最长标签的实际宽度，算出输入列<b>需要右移多少</b>（中文放得下时是 0，排版与设计器一致）；</item>
        /// <item>输入列整体右移同样的量：文本框<b>等量收窄</b>（右边界不动，和右边控件
        ///       【浏览...】、【显示】勾选、分组框右沿的对齐不会乱），下拉框与数字框<b>保持原宽</b>
        ///       （右边的下拉列表里是日语预设名，收窄会被截断）；</item>
        /// <item>「超时」右边的「网关 ID」跟着走：标签紧跟数字框，输入框右端仍贴住原来的右边界；</item>
        /// <item>语言来回切换时按<b>增量</b>（<see cref="_inputColumnShift"/>）挪，不会越挪越右。</item>
        /// </list>
        /// </summary>
        private void LayoutLabeledInputs()
        {
            if (_labeledInputs == null || _labeledInputs.Length == 0 || txtBaseUrl == null)
            {
                return;
            }

            // 基线 = 当前坐标把上次的右移量减回去（设计器坐标 + DPI 缩放后的值）
            int baseInputLeft = _labeledInputs[0].Input.Left - _inputColumnShift;
            int labelLeft = _labeledInputs[0].Label.Left;
            int maxLabelWidth = 0;

            foreach (LabeledInput item in _labeledInputs)
            {
                labelLeft = Math.Min(labelLeft, item.Label.Left);
                maxLabelWidth = Math.Max(maxLabelWidth,
                    Math.Max(item.Label.Width, item.Label.PreferredWidth));
            }

            // 缩放倍数：设计器里文本框高 22，按实际高度反推（与 PdfPreviewForm.GetToolbarScale 同一手法）
            float scale = txtBaseUrl.Height <= 0 ? 1F : txtBaseUrl.Height / 22F;

            if (scale <= 0F)
            {
                scale = 1F;
            }

            int gap = Math.Max(6, (int)Math.Round(LabelInputGap * scale));
            int shift = Math.Max(0, labelLeft + maxLabelWidth + gap - baseInputLeft);
            int difference = shift - _inputColumnShift;

            if (_gatewayRight <= 0)
            {
                // 第一次（DPI 缩放后）记下的右边界：之后「网关 ID」框一直贴住它
                _gatewayRight = txtGateway.Right;
            }

            if (difference != 0)
            {
                foreach (LabeledInput item in _labeledInputs)
                {
                    item.Input.Left += difference;

                    if (!item.KeepWidth)
                    {
                        item.Input.Width = Math.Max(80, item.Input.Width - difference);
                    }
                }

                // 与输入列左对齐的说明行 / 勾选项：一起右移，说明行右边界不动
                lblProviderNote.Left += difference;
                lblProviderNote.Width = Math.Max(120, lblProviderNote.Width - difference);
                chkClaudeAuto.Left += difference;

                // 「网关 ID」标签跟着「超时」数字框走；输入框的位置由 PlaceGatewayRow 按标签宽度重排
                lblGateway.Left += difference;

                _inputColumnShift = shift;
            }

            // 位置没变也要再放一次：「网关 ID」标签本身会随语言变宽（输入框要被往后让）
            PlaceGatewayRow(scale);

            // 说明行的宽度也跟着输入列挪，换行行数会变：重新按换行后的高度撑开
            LayoutProviderNote();
        }

        /// <summary>
        /// 「调用方式」下面的说明行（<see cref="lblProviderNote"/>）按<b>实际文字换行后的高度</b>撑开：
        /// 说明在日语下比中文长得多（Cloudflare 那条有 4 行），固定 20 像素的单行高度会把后半截裁掉。
        /// 分组框跟着变高，下面的控件整体下移同样的量，窗口客户区也变高 —— 不会压到下面的控件。
        /// <para>
        /// 中文 / 日语来回切换时按<b>增量</b>增减（基线在设计器坐标经过 DPI 缩放后的第一次排版时记下），
        /// 不会越撑越高。构造里（句柄还没建）不排版：此时 DPI 缩放还没做，等 <see cref="OnLoad"/> 统一排。
        /// </para>
        /// </summary>
        private void LayoutProviderNote()
        {
            if (!IsHandleCreated || lblProviderNote == null || grpProvider == null)
            {
                return;
            }

            if (!_providerNoteBaselineReady)
            {
                _providerNoteBaselineReady = true;
                _providerNoteBaseHeight = lblProviderNote.Height;
                _providerNoteBaseGroupHeight = grpProvider.Height;
                _providerNoteBaseClientHeight = ClientSize.Height;
                _providerNoteFollowers = new Control[]
                {
                    grpConnection, grpCli, lblStatus, btnTest, btnOpenFolder, btnSave, btnCancel
                };
                _providerNoteFollowerTops = new int[_providerNoteFollowers.Length];

                for (int i = 0; i < _providerNoteFollowers.Length; i++)
                {
                    _providerNoteFollowerTops[i] = _providerNoteFollowers[i].Top;
                }
            }

            // 按当前宽度量出换行后的高度（Label 在 AutoSize = false 时自动换行）
            int needed = lblProviderNote.GetPreferredSize(new Size(lblProviderNote.Width, 0)).Height;
            int extra = Math.Max(0, needed - _providerNoteBaseHeight);

            if (extra == _providerNoteExtra)
            {
                return;
            }

            _providerNoteExtra = extra;
            lblProviderNote.Height = _providerNoteBaseHeight + extra;
            grpProvider.Height = _providerNoteBaseGroupHeight + extra;

            for (int i = 0; i < _providerNoteFollowers.Length; i++)
            {
                _providerNoteFollowers[i].Top = _providerNoteFollowerTops[i] + extra;
            }

            ClientSize = new Size(ClientSize.Width, _providerNoteBaseClientHeight + extra);
        }

        /// <summary>
        /// 「网关 ID」一行：「超时」右边的标签按自己文字的宽度定位，输入框紧跟在标签后面，
        /// 右端仍贴住第一次记下的右边界（<see cref="_gatewayRight"/>）。
        /// </summary>
        private void PlaceGatewayRow(float scale)
        {
            int labelWidth = Math.Max(lblGateway.Width, lblGateway.PreferredWidth);
            int labelGap = Math.Max(4, (int)Math.Round(18F * scale));
            int inputGap = Math.Max(4, (int)Math.Round(GatewayInputGap * scale));

            lblGateway.Left = Math.Max(lblGateway.Left, numTimeout.Right + labelGap);
            txtGateway.Left = lblGateway.Left + labelWidth + inputGap;
            txtGateway.Width = Math.Max(80, _gatewayRight - txtGateway.Left);
        }

        /// <summary>用当前生效的配置（用户设置 → App.config → 默认值）填充控件。</summary>
        private void LoadCurrentSettings()
        {
            _loading = true;

            try
            {
                AiApiOptions current = AiApiOptions.FromConfiguration();

                txtBaseUrl.Text = current.BaseUrl;
                txtApiKey.Text = current.ApiKey;
                numTimeout.Value = ClampTimeout(current.TimeoutSeconds);

                FillEndpointPresets(current.BaseUrl);
                FillModelPresets(current.Model);
                FillProviderPresets(current.Provider);
                txtGateway.Text = current.GatewayId;
                // 路径留空 = 自动查找（一般情况），此时勾上「自动查找」并禁用路径框
                chkClaudeAuto.Checked = current.ClaudeCliPath.Length == 0;
                txtClaudePath.Text = current.ClaudeCliPath;
                txtClaudeModel.Text = current.ClaudeModel;
                txtClaudeEnv.Text = current.ClaudeCliEnvironment;
                UpdateProviderUi();

                if (!string.IsNullOrEmpty(AiApiOptions.LastSettingsError))
                {
                    lblStatus.ForeColor = Color.FromArgb(198, 40, 40);
                    UiLocalization.SetText(lblStatus, "用户配置文件读取失败：" + AiApiOptions.LastSettingsError);
                }
                else if (!string.IsNullOrEmpty(AiApiOptions.LastConfigurationError))
                {
                    lblStatus.ForeColor = Color.FromArgb(198, 40, 40);
                    UiLocalization.SetText(lblStatus, "App.config 读取失败：" + AiApiOptions.LastConfigurationError);
                }
                else
                {
                    lblStatus.ForeColor = Color.FromArgb(52, 73, 94);
                    UiLocalization.SetText(lblStatus, "当前配置来源：" + current.ConfigurationSource +
                        (current.IsBuiltInApiKey
                            ? "（密钥未配置，已自动使用" + current.BuiltInKeyNote + "）"
                            : string.Empty));
                }
            }
            finally
            {
                _loading = false;
            }
        }

        /// <summary>填充服务端点下拉列表，并选中与当前地址匹配的预设。</summary>
        private void FillEndpointPresets(string baseUrl)
        {
            cboEndpointPreset.Items.Clear();
            int matchedIndex = -1;

            for (int i = 0; i < EndpointPresets.Length; i++)
            {
                cboEndpointPreset.Items.Add(EndpointPresets[i]);

                if (EndpointPresets[i].BaseUrl.Length > 0 &&
                    string.Equals(EndpointPresets[i].BaseUrl, baseUrl, StringComparison.OrdinalIgnoreCase))
                {
                    matchedIndex = i;
                }
            }

            // 未匹配到预设时选中“自定义”，由用户决定是否修改地址
            cboEndpointPreset.SelectedIndex = matchedIndex >= 0 ? matchedIndex : EndpointPresets.Length - 1;
        }

        /// <summary>填充模型下拉列表；当前模型不在预设中时插入到首位并选中。</summary>
        private void FillModelPresets(string model)
        {
            cboModel.Items.Clear();

            foreach (string preset in ModelPresets)
            {
                cboModel.Items.Add(preset);
            }

            if (!string.IsNullOrWhiteSpace(model) && !cboModel.Items.Contains(model))
            {
                cboModel.Items.Insert(0, model);
            }

            cboModel.Text = string.IsNullOrWhiteSpace(model) ? AiApiOptions.DefaultModel : model;
        }

        /// <summary>填充调用方式下拉列表，并选中当前配置的方式。</summary>
        private void FillProviderPresets(string provider)
        {
            cboProvider.Items.Clear();

            foreach (ProviderPreset preset in ProviderPresets)
            {
                cboProvider.Items.Add(preset);
            }

            string key = AiApiOptions.NormalizeProvider(provider);
            int matchedIndex = 0;

            for (int i = 0; i < ProviderPresets.Length; i++)
            {
                if (string.Equals(ProviderPresets[i].Key, key, StringComparison.Ordinal))
                {
                    matchedIndex = i;
                }
            }

            cboProvider.SelectedIndex = matchedIndex;
        }

        /// <summary>当前下拉框选中的调用方式（api / cloudflare / claude-cli）。</summary>
        private string SelectedProvider
        {
            get
            {
                ProviderPreset preset = cboProvider.SelectedItem as ProviderPreset;

                return preset == null ? AiApiOptions.ProviderCompatibleApi : preset.Key;
            }
        }

        /// <summary>当前选中的是不是 Cloudflare AI Gateway。</summary>
        private bool IsCloudflareSelected
        {
            get
            {
                return string.Equals(SelectedProvider, AiApiOptions.ProviderCloudflare,
                    StringComparison.Ordinal);
            }
        }

        /// <summary>按调用方式切换要显示的参数区（云端接口 / Cloudflare / 本机 Claude Code CLI）。</summary>
        private void UpdateProviderUi()
        {
            bool cli = string.Equals(SelectedProvider, AiApiOptions.ProviderClaudeCodeCli,
                StringComparison.Ordinal);

            grpConnection.Visible = !cli;
            grpCli.Visible = cli;

            UpdateClaudePathUi();
            UpdateGatewayUi();
            UpdateProviderNote();
        }

        /// <summary>「网关 ID」只对 Cloudflare 有意义：不选 Cloudflare 时整行隐藏。</summary>
        private void UpdateGatewayUi()
        {
            // 只看调用方式本身：不能再看 grpConnection.Visible ——
            // 窗口还没显示时（构造里 LoadCurrentSettings → UpdateProviderUi）它的 Visible 恒为 false，
            // 保存的调用方式本来就是 Cloudflare 时这一行会一直不出来；选 CLI 时它跟着 grpConnection 一起隐藏。
            bool cloudflare = IsCloudflareSelected;

            lblGateway.Visible = cloudflare;
            txtGateway.Visible = cloudflare;
            txtGateway.Enabled = cloudflare && !_busy;
        }

        /// <summary>切换调用方式时立刻切换参数区（不写配置）。</summary>
        private void CboProvider_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_loading)
            {
                return;
            }

            ApplyProviderDefaults();
            UpdateProviderUi();
        }

        /// <summary>
        /// 切换调用方式时把「接口地址 / 模型 / 网关 ID」带到该方式的内置值：
        /// 只在当前值是空的、或还是另一种方式的内置值时才替换（用户自己填的地址 / 模型不动）。
        /// </summary>
        private void ApplyProviderDefaults()
        {
            if (IsCloudflareSelected)
            {
                if (IsUnsetOr(txtBaseUrl.Text, AiApiOptions.DefaultBaseUrl))
                {
                    txtBaseUrl.Text = AiApiOptions.CloudflareDefaultBaseUrl;
                }

                if (IsUnsetOr(cboModel.Text, AiApiOptions.DefaultModel))
                {
                    cboModel.Text = AiApiOptions.CloudflareDefaultModel;
                }

                if (txtGateway.Text.Trim().Length == 0)
                {
                    txtGateway.Text = AiApiOptions.CloudflareDefaultGatewayId;
                }

                // 密钥框还是空的时候，顺手填上内置的 Cloudflare 令牌（cfut_…），
                // 这样「只选这个选项就能用」；密钥框里还是另一个调用方式的内置密钥
                // （例如内置的 ModelArts 测试 Key）时也换掉 —— 否则会被当成 Cloudflare
                // API 令牌打到 /ai/v1，返回 401 / 10000。用户自己填的密钥不动。
                if (txtApiKey.Text.Trim().Length == 0 || AiApiOptions.IsForeignBuiltInApiKey(
                    txtApiKey.Text, AiApiOptions.ProviderCloudflare))
                {
                    txtApiKey.Text = AiApiOptions.CloudflareDefaultApiToken;
                }

                return;
            }

            if (IsUnsetOr(txtBaseUrl.Text, AiApiOptions.CloudflareDefaultBaseUrl))
            {
                txtBaseUrl.Text = AiApiOptions.DefaultBaseUrl;
            }

            if (IsUnsetOr(cboModel.Text, AiApiOptions.CloudflareDefaultModel))
            {
                cboModel.Text = AiApiOptions.DefaultModel;
            }

            // 离开 Cloudflare 时把「内置 Cloudflare 令牌」清掉，避免把它带到别的接口地址
            if (string.Equals(txtApiKey.Text.Trim(), AiApiOptions.CloudflareDefaultApiToken,
                StringComparison.Ordinal))
            {
                txtApiKey.Text = string.Empty;
            }

            txtGateway.Text = string.Empty;
        }

        /// <summary>文字为空，或与给定值相同（忽略大小写与末尾的 /）。</summary>
        private static bool IsUnsetOr(string text, string expected)
        {
            string value = (text ?? string.Empty).Trim().TrimEnd('/');

            return value.Length == 0 ||
                string.Equals(value, (expected ?? string.Empty).Trim().TrimEnd('/'),
                    StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>勾选 / 取消「自动查找」时切换路径框可用状态，并刷新提示。</summary>
        private void ChkClaudeAuto_CheckedChanged(object sender, EventArgs e)
        {
            if (_loading)
            {
                return;
            }

            UpdateClaudePathUi();
            UpdateProviderNote();
        }

        /// <summary>
        /// 路径框只在「不自动查找」时可编辑：默认自动查找（PATH → 常见安装位置），
        /// 用户在本机 cmd 里能直接敲 claude 的话，这里什么都不用填。
        /// </summary>
        private void UpdateClaudePathUi()
        {
            bool manual = !chkClaudeAuto.Checked;

            txtClaudePath.Enabled = manual && !_busy;
            btnBrowseClaude.Enabled = manual && !_busy;
        }

        /// <summary>界面上的 claude 路径：勾选「自动查找」时视为空（= 自动）。</summary>
        private string ClaudeCliPathFromUi
        {
            get { return chkClaudeAuto.Checked ? string.Empty : txtClaudePath.Text.Trim(); }
        }

        /// <summary>刷新「调用方式」下面的提示行：cli 模式显示实际找到的 claude 位置。</summary>
        private void UpdateProviderNote()
        {
            string note;

            if (IsCloudflareSelected)
            {
                note = "Cloudflare：cfut_ 令牌走网关统一入口 gateway.ai.cloudflare.com/v1/<账号>/<网关>" +
                    "（cf-aig-authorization + 步骤数组）；其它 API 令牌走 api.cloudflare.com/…/ai/v1（Authorization）。";
            }
            else if (!string.Equals(SelectedProvider, AiApiOptions.ProviderClaudeCodeCli, StringComparison.Ordinal))
            {
                note = "云端接口：OpenAI 兼容的 /chat/completions。";
            }
            else
            {
                string resolvedPath;
                string error;

                note = ClaudeCodeCliClient.TryResolveExecutable(ClaudeCliPathFromUi, out resolvedPath, out error)
                    ? "本地 Claude Code：已找到 " + resolvedPath
                    : "本地 Claude Code：未找到 claude（请先在终端确认能运行 claude）";
            }

            UiLocalization.SetText(lblProviderNote, note);

            // 提示文字变了（换行行数会变）：按新文字重新撑开说明行
            LayoutProviderNote();
        }

        /// <summary>
        /// 选择 claude.exe / claude.cmd 的位置（只有装在非常规位置时才需要；选完自动取消「自动查找」）。
        /// </summary>
        private void BtnBrowseClaude_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = UiText.T("选择 Claude Code 程序（claude.exe / claude.cmd）");
                dialog.Filter = "claude（claude.exe / claude.cmd）|claude.exe;claude.cmd;*.exe;*.cmd|所有文件 (*.*)|*.*";

                string current = txtClaudePath.Text.Trim();

                if (current.Length == 0)
                {
                    // 没填过时，从自动找到的位置开始找（找不到就保持系统默认目录）
                    string resolvedPath;
                    string resolveError;

                    current = ClaudeCodeCliClient.TryResolveExecutable(string.Empty,
                        out resolvedPath, out resolveError) ? resolvedPath : string.Empty;
                }

                try
                {
                    string directory = Path.GetDirectoryName(current);

                    if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                    {
                        dialog.InitialDirectory = directory;
                    }
                }
                catch (Exception)
                {
                    // 路径异常时用系统默认目录
                }

                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    // 手工指定了路径 → 自动取消「自动查找」，否则填的路径会被忽略
                    chkClaudeAuto.Checked = false;
                    txtClaudePath.Text = dialog.FileName;
                    UpdateProviderNote();
                }
            }
        }

        /// <summary>校验「追加环境变量」的格式（KEY=VALUE，用 ; 分隔）。</summary>
        private static bool TryValidateEnvironment(string text, out string error)
        {
            error = string.Empty;

            try
            {
                ClaudeCodeCliClient.ParseEnvironment(text);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }


        /// <summary>把配置中的超时限制在下拉框允许的范围内。</summary>
        private decimal ClampTimeout(int timeoutSeconds)
        {
            decimal value = timeoutSeconds > 0 ? timeoutSeconds : AiApiOptions.DefaultTimeoutSeconds;

            if (value < numTimeout.Minimum)
            {
                value = numTimeout.Minimum;
            }

            if (value > numTimeout.Maximum)
            {
                value = numTimeout.Maximum;
            }

            return value;
        }

        /// <summary>选择服务端点预设时自动填写接口地址。</summary>
        private void CboEndpointPreset_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_loading)
            {
                return;
            }

            EndpointPreset preset = cboEndpointPreset.SelectedItem as EndpointPreset;

            if (preset == null || preset.BaseUrl.Length == 0)
            {
                // “自定义”保留当前地址，交给用户手工编辑
                txtBaseUrl.Focus();
                return;
            }

            txtBaseUrl.Text = preset.BaseUrl;
        }

        /// <summary>勾选“显示”时取消密钥掩码。</summary>
        private void ChkShowKey_CheckedChanged(object sender, EventArgs e)
        {
            txtApiKey.UseSystemPasswordChar = !chkShowKey.Checked;
        }

        /// <summary>保存设置并返回 DialogResult.OK（由主界面据此刷新提示）。</summary>
        private void BtnSave_Click(object sender, EventArgs e)
        {
            string error;
            AiSettings settings = BuildSettings(out error);

            if (settings == null)
            {
                ShowValidationError(error);
                return;
            }

            if (!AiSettingsStore.Save(settings, out error))
            {
                lblStatus.ForeColor = Color.FromArgb(198, 40, 40);
                UiLocalization.SetText(lblStatus, "保存失败：" + error);
                ShowMessage("保存设置失败：\n" + error, "错误",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            DialogResult = DialogResult.OK;
            Close();
        }

        /// <summary>取消（不写入配置文件）。</summary>
        private void BtnCancel_Click(object sender, EventArgs e)
        {
            DialogResult = DialogResult.Cancel;
            Close();
        }

        /// <summary>
        /// 用当前输入测试接口连通性（不写入配置文件），
        /// 便于在保存前确认地址、模型与密钥是否可用。
        /// </summary>
        private async void BtnTest_Click(object sender, EventArgs e)
        {
            if (_busy)
            {
                return;
            }

            string error;
            AiSettings settings = BuildSettings(out error);

            if (settings == null)
            {
                ShowValidationError(error);
                return;
            }

            // 测试连接使用较短超时，避免界面长时间无响应；
            // 本机 Claude Code CLI 首次启动 + 模型响应可能较慢，给到设置里的超时（最多 300 秒）；
            // Cloudflare（Workers AI）冷启动偶尔要几十秒，给到 60 秒。
            bool cloudflareProvider = string.Equals(settings.Provider, AiApiOptions.ProviderCloudflare,
                StringComparison.Ordinal);
            int testTimeoutSeconds =
                string.Equals(settings.Provider, AiApiOptions.ProviderClaudeCodeCli, StringComparison.Ordinal)
                    ? Math.Min(settings.TimeoutSeconds, 300)
                    : (cloudflareProvider
                        ? Math.Min(settings.TimeoutSeconds, 60)
                        : Math.Min(settings.TimeoutSeconds, TestTimeoutSeconds));

            AiApiOptions options = new AiApiOptions(settings.BaseUrl, settings.ApiKey, settings.Model,
                testTimeoutSeconds, AiApiOptions.SourceUserSettings,
                settings.Provider, settings.ClaudeCliPath, settings.ClaudeModel,
                settings.ClaudeCliEnvironment, settings.GatewayId);

            SetBusy(true, options.IsClaudeCodeCli
                ? "正在调用本机 Claude Code CLI（首次启动可能较慢）..."
                : (options.IsCloudflare && options.GatewayId.Length > 0
                    ? "正在通过 Cloudflare 网关 " + options.GatewayId + " 连接 ..."
                    : "正在连接 " + options.Endpoint + " ..."));

            try
            {
                ChatCompletionClient client = new ChatCompletionClient(options);

                // 用匿名方法（delegate）代替 Lambda 表达式：Task.Run 需要一个无参委托
                Func<string> testWork = delegate
                {
                    return client.Complete("你是接口连通性测试助手。",
                        "请只回复 OK 两个字符，不要输出任何其它内容。");
                };

                string reply = await Task.Run(testWork);

                // 顺带显示这次测试消耗的 token（接口没返回用量时不显示）
                string usageNote = client.LastUsage == null || !client.LastUsage.IsAvailable
                    ? string.Empty
                    : "（" + client.LastUsage.Describe() + "）";

                SetBusy(false, string.Empty);
                lblStatus.ForeColor = Color.FromArgb(46, 125, 50);
                UiLocalization.SetText(lblStatus, (options.IsClaudeCodeCli
                    ? "调用成功，Claude 返回：" + Shorten(reply, 60)
                    : "连接成功，模型返回：" + Shorten(reply, 60)) + usageNote);
            }
            catch (Exception ex)
            {
                SetBusy(false, string.Empty);
                lblStatus.ForeColor = Color.FromArgb(198, 40, 40);
                UiLocalization.SetText(lblStatus, "连接失败：" + Shorten(ex.Message, 200));
            }
        }

        /// <summary>打开用户配置所在目录，便于手工查看或备份。</summary>
        private void BtnOpenFolder_Click(object sender, EventArgs e)
        {
            try
            {
                Directory.CreateDirectory(AiSettingsStore.SettingsFolderPath);
                Process.Start("explorer.exe", "\"" + AiSettingsStore.SettingsFolderPath + "\"");
            }
            catch (Exception ex)
            {
                ShowMessage("打开配置目录失败：\n" + ex.Message, "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>把界面上的输入整理为设置对象；校验失败时返回 null 并给出原因。</summary>
        private AiSettings BuildSettings(out string error)
        {
            error = string.Empty;

            string provider = SelectedProvider;
            bool cli = string.Equals(provider, AiApiOptions.ProviderClaudeCodeCli, StringComparison.Ordinal);
            bool cloudflare = string.Equals(provider, AiApiOptions.ProviderCloudflare, StringComparison.Ordinal);
            string baseUrl = txtBaseUrl.Text.Trim();
            string apiKey = txtApiKey.Text.Trim();
            string model = cboModel.Text.Trim();
            string gatewayId = txtGateway.Text.Trim();
            string claudeCliPath = ClaudeCliPathFromUi;
            string claudeModel = txtClaudeModel.Text.Trim();
            string claudeCliEnvironment = txtClaudeEnv.Text.Trim();

            // Cloudflare：资料里给的 …/ai/run 也允许直接粘进来，统一整理成 …/ai/v1
            if (cloudflare)
            {
                baseUrl = AiApiOptions.NormalizeCloudflareBaseUrl(baseUrl);
            }

            // 本机 Claude Code：不要求接口地址 / 密钥，只校验「路径能不能找到」与「环境变量格式」
            if (cli)
            {
                if (claudeCliPath.Length > 0 && ClaudeCodeCliClient.FindOnPath(claudeCliPath).Length == 0)
                {
                    error = "找不到 claude 程序：" + claudeCliPath +
                        "（请确认路径，或勾选「自动查找」让它按 PATH / 常见安装位置查找）";
                    return null;
                }

                string environmentError;

                if (!TryValidateEnvironment(claudeCliEnvironment, out environmentError))
                {
                    error = environmentError;
                    return null;
                }

                return new AiSettings
                {
                    BaseUrl = baseUrl,
                    ApiKey = apiKey,
                    Model = model,
                    TimeoutSeconds = (int)numTimeout.Value,
                    Provider = AiApiOptions.ProviderClaudeCodeCli,
                    GatewayId = gatewayId,
                    ClaudeCliPath = claudeCliPath,
                    ClaudeModel = claudeModel,
                    ClaudeCliEnvironment = claudeCliEnvironment
                };
            }

            if (baseUrl.Length == 0)
            {
                error = cloudflare
                    ? "请填写 Cloudflare 的接口地址（例：https://api.cloudflare.com/client/v4/accounts/<账号>/ai/v1）。"
                    : "请填写接口地址（例如 https://api-ap-southeast-1.modelarts-maas.com/v1）。";
                return null;
            }

            Uri uri;

            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                error = "接口地址必须是 http:// 或 https:// 开头的完整地址。";
                return null;
            }

            if (apiKey.Length == 0)
            {
                error = "请填写 API Key（或把调用方式切换为「本地 Claude Code CLI」）。";
                return null;
            }

            // 切换调用方式后密钥没换：内置的 ModelArts 测试 Key 打到 Cloudflare 会 401 / 10000，
            // 内置的 Cloudflare 网关令牌也不能拿去打别的服务 —— 保存 / 测试前直接拦住。
            if (cloudflare && AiApiOptions.IsForeignBuiltInApiKey(apiKey, AiApiOptions.ProviderCloudflare))
            {
                error = "API Key 现在是内置的 ModelArts 测试密钥，不是 Cloudflare 令牌。" +
                    "请重新选择一次「调用方式」（会自动换成内置的 cfut_ 网关令牌），" +
                    "或填入网关 Settings → Create authentication token 生成的 cfut_ 令牌。";
                return null;
            }

            if (!cloudflare && AiApiOptions.IsForeignBuiltInApiKey(apiKey, AiApiOptions.ProviderCompatibleApi))
            {
                error = "API Key 现在是内置的 Cloudflare 网关令牌（cfut_…），不能用于云端接口。" +
                    "请改填要连接的服务自己的 API Key，或把「调用方式」切换为 Cloudflare AI Gateway。";
                return null;
            }

            if (model.Length == 0)
            {
                error = "请选择或填写模型名称。";
                return null;
            }

            if (cloudflare && baseUrl.IndexOf("cloudflare.com", StringComparison.OrdinalIgnoreCase) < 0)
            {
                error = "Cloudflare 的接口地址应当是 https://api.cloudflare.com/client/v4/accounts/<账号>/ai/v1" +
                    "（或网关统一入口 https://gateway.ai.cloudflare.com/v1/<账号>/<网关>）。";
                return null;
            }

            return new AiSettings
            {
                BaseUrl = baseUrl,
                ApiKey = apiKey,
                Model = model,
                TimeoutSeconds = (int)numTimeout.Value,
                Provider = cloudflare
                    ? AiApiOptions.ProviderCloudflare
                    : AiApiOptions.ProviderCompatibleApi,
                GatewayId = gatewayId,
                ClaudeCliPath = claudeCliPath,
                ClaudeModel = claudeModel,
                ClaudeCliEnvironment = claudeCliEnvironment
            };
        }

        /// <summary>显示校验提示并把焦点移到需要补填的控件。</summary>
        private void ShowValidationError(string message)
        {
            lblStatus.ForeColor = Color.FromArgb(239, 108, 0);
            UiLocalization.SetText(lblStatus, message);
            ShowMessage(message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);

            if (IsCloudflareSelected && message.IndexOf("Cloudflare", StringComparison.Ordinal) >= 0)
            {
                txtBaseUrl.Focus();
            }
            else if (message.IndexOf("接口地址", StringComparison.Ordinal) >= 0)
            {
                txtBaseUrl.Focus();
            }
            else if (message.IndexOf("API Key", StringComparison.Ordinal) >= 0)
            {
                txtApiKey.Focus();
            }
            else if (message.IndexOf("模型", StringComparison.Ordinal) >= 0)
            {
                cboModel.Focus();
            }
            else if (message.IndexOf("claude 程序", StringComparison.Ordinal) >= 0)
            {
                if (!chkClaudeAuto.Checked)
                {
                    txtClaudePath.Focus();
                }
            }
            else if (message.IndexOf("环境变量", StringComparison.Ordinal) >= 0)
            {
                txtClaudeEnv.Focus();
            }
        }

        /// <summary>统一弹窗：标题 / 正文都按当前语言翻译（正文里的动态部分由对照表的模板匹配处理）。</summary>
        private DialogResult ShowMessage(string message, string caption,
            MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            return MessageBox.Show(this, UiText.Translate(message), UiText.T(caption), buttons, icon);
        }

        /// <summary>测试连接期间锁定输入控件并显示进度文字。</summary>
        private void SetBusy(bool busy, string status)
        {
            _busy = busy;
            UseWaitCursor = busy;

            cboProvider.Enabled = !busy;
            cboEndpointPreset.Enabled = !busy;
            txtBaseUrl.Enabled = !busy;
            cboModel.Enabled = !busy;
            txtApiKey.Enabled = !busy;
            chkShowKey.Enabled = !busy;
            txtGateway.Enabled = !busy;
            chkClaudeAuto.Enabled = !busy;
            txtClaudePath.Enabled = !busy;
            btnBrowseClaude.Enabled = !busy;
            txtClaudeModel.Enabled = !busy;
            txtClaudeEnv.Enabled = !busy;
            numTimeout.Enabled = !busy;
            btnTest.Enabled = !busy;
            btnSave.Enabled = !busy;

            // 勾着「自动查找」时路径框保持禁用（上面统一按 busy 置位后再纠正一次）
            UpdateClaudePathUi();

            // 「网关 ID」只有 Cloudflare 时可编辑（同样按 busy 再纠正一次）
            UpdateGatewayUi();

            UiLocalization.SetText(btnTest, busy ? "测试中..." : "测试连接");

            if (!string.IsNullOrEmpty(status))
            {
                lblStatus.ForeColor = Color.FromArgb(230, 126, 34);
                UiLocalization.SetText(lblStatus, status);
            }
        }

        /// <summary>测试连接进行中不允许关闭窗口，避免回调访问已释放的控件。</summary>
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_busy)
            {
                e.Cancel = true;
                lblStatus.ForeColor = Color.FromArgb(230, 126, 34);
                UiLocalization.SetText(lblStatus, "测试连接进行中，请稍候...");
                return;
            }

            base.OnFormClosing(e);
        }

        /// <summary>把多行文本压成单行并截断，用于状态栏显示。</summary>
        private static string Shorten(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text))
            {
                return "（空）";
            }

            string singleLine = text.Replace("\r", " ").Replace("\n", " ").Trim();

            return singleLine.Length <= maxLength
                ? singleLine
                : singleLine.Substring(0, maxLength) + "...";
        }

        /// <summary>「左边的标题标签 + 右边的输入控件」配对（见 <see cref="LayoutLabeledInputs"/>）。</summary>
        private sealed class LabeledInput
        {
            public LabeledInput(Label label, Control input, bool keepWidth)
            {
                Label = label;
                Input = input;
                KeepWidth = keepWidth;
            }

            /// <summary>左边的标题标签（AutoSize，语言不同宽度不同）。</summary>
            public Label Label { get; private set; }

            /// <summary>右边的输入控件（文本框 / 下拉框 / 数字框）。</summary>
            public Control Input { get; private set; }

            /// <summary>
            /// 右移时是否保持原宽度：下拉框（右边没有别的控件，收窄会截断预设名）与
            /// 数字框（很窄，收窄后数字和上下箭头会挤在一起）保持原宽，只有文本框等量收窄。
            /// </summary>
            public bool KeepWidth { get; private set; }
        }

        /// <summary>调用方式下拉列表项。</summary>
        private sealed class ProviderPreset
        {
            public ProviderPreset(string name, string key)
            {
                Name = name;
                Key = key;
            }

            /// <summary>下拉列表中显示的名称（中文原文，日语查对照表）。</summary>
            public string Name { get; private set; }

            /// <summary>配置里保存的值（api / cloudflare / claude-cli）。</summary>
            public string Key { get; private set; }

            public override string ToString()
            {
                return UiText.T(Name);
            }
        }

        /// <summary>服务端点下拉列表项。</summary>
        private sealed class EndpointPreset
        {
            public EndpointPreset(string name, string baseUrl)
            {
                Name = name;
                BaseUrl = baseUrl;
            }

            /// <summary>下拉列表中显示的名称。</summary>
            public string Name { get; private set; }

            /// <summary>接口地址；为空表示“自定义（手动填写）”。</summary>
            public string BaseUrl { get; private set; }

            public override string ToString()
            {
                // 下拉列表里显示的名称：中文原文照写在 EndpointPresets 里，日语查对照表
                return UiText.T(Name);
            }
        }
    }
}
