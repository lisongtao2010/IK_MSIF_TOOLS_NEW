using System;
using System.Drawing;
using System.Windows.Forms;
using MSIFAITOOLS.Services;

namespace MSIFAITOOLS
{
    /// <summary>
    /// SQL Server 连接信息维护画面（两个连接共用一套画面，按构造参数切换）：
    /// <list type="bullet">
    /// <item><c>connJP1</c>（默认）= genpin 库：部材名置换表 <c>T_M_MergeName</c> /
    ///       【CMD 分析】第 6 步 <c>T_M_PartsMaster</c>；</item>
    /// <item><c>connJP2</c> = MSIF 库：部材 mapping <c>DL_BuhinBuzaiMapping</c>。</item>
    /// </list>
    ///
    /// <para>
    /// 保存到 <c>%APPDATA%\MSIFAITOOLS\mapping-db-settings.json</c> 里<b>各自的</b> <c>connJP1</c> / <c>connJP2</c>
    /// 分节（密码用 DPAPI 加密），互不影响。保存后立即生效：<c>connJP1</c> 会让【部材名面板】/ 程序启动时的
    /// 整表预读用新连接重新读表；<c>connJP2</c> 在下一次保存部品基本信息时按新连接写入，无需重启程序。
    /// 【测试连接】会真的连一次数据库，并顺带检查对应表是否存在。
    /// </para>
    ///
    /// <para>
    /// 取值优先级见 <see cref="MemberMappingDbSettingsStore.ResolveByName"/>：
    /// 环境变量 → 本画面保存的用户配置 → App.config 的具名连接 → 内置默认值。
    /// </para>
    /// </summary>
    public partial class MemberMappingDbSettingsForm : Form
    {
        /// <summary>正常状态的文字颜色。</summary>
        private static readonly Color NormalColor = Color.FromArgb(52, 73, 94);

        /// <summary>失败 / 警告的文字颜色。</summary>
        private static readonly Color FailedColor = Color.FromArgb(198, 40, 40);

        /// <summary>进行中（连接 / 保存）的文字颜色。</summary>
        private static readonly Color BusyColor = Color.FromArgb(230, 126, 34);

        /// <summary>这次维护的具名连接（<c>connJP1</c> / <c>connJP2</c>）。</summary>
        private readonly string _connectionName;

        /// <summary>测试连接 / 保存进行中（此时锁定输入与关闭）。</summary>
        private bool _busy;

        // ───────────── 说明行 / 状态行自动换行（见 LayoutWrappedLabels） ─────────────

        /// <summary>说明行（<see cref="lblHint"/>）下面的控件（说明行变高时整体下移）。</summary>
        private Control[] _hintFollowers;

        /// <summary>状态行（<see cref="lblStatus"/>）下面的控件（状态行变高时整体下移）。</summary>
        private Control[] _statusFollowers;

        /// <summary>上面两组控件的设计器基线 Top（第一次排版时记下）。</summary>
        private int[] _hintFollowerTops;

        /// <summary>状态行下面控件的设计器基线 Top。</summary>
        private int[] _statusFollowerTops;

        /// <summary>说明行 / 状态行 / 窗口客户区的设计器基线高度。</summary>
        private int _hintBaseHeight;

        /// <summary>状态行的设计器基线高度。</summary>
        private int _statusBaseHeight;

        /// <summary>窗口客户区的设计器基线高度。</summary>
        private int _baseClientHeight;

        /// <summary>当前已经加给说明行 / 状态行的额外高度（语言来回切换时按增量增减）。</summary>
        private int _hintExtra;

        /// <summary>当前已经加给状态行的额外高度。</summary>
        private int _statusExtra;

        /// <summary>基线是否已经记过（DPI 缩放完成后的第一次排版时记）。</summary>
        private bool _layoutBaselineReady;

        /// <summary>默认维护 <c>connJP1</c>（部材名置换表 / genpin）的连接信息。</summary>
        public MemberMappingDbSettingsForm()
            : this(MemberMappingDbSettings.JP1ConnectionName)
        {
        }

        /// <summary>
        /// 维护指定具名连接的连接信息（主画面【接続① genpin】/【接続② MSIF】各开一个）。
        /// 两个连接各自保存在配置文件的 <c>connJP1</c> / <c>connJP2</c> 分节里，互不影响。
        /// </summary>
        /// <param name="connectionName">
        /// 具名连接：<see cref="MemberMappingDbSettings.JP1ConnectionName"/>（默认）或
        /// <see cref="MemberMappingDbSettings.JP2ConnectionName"/>。
        /// </param>
        public MemberMappingDbSettingsForm(string connectionName)
        {
            _connectionName = string.Equals(connectionName, MemberMappingDbSettings.JP2ConnectionName,
                StringComparison.OrdinalIgnoreCase)
                ? MemberMappingDbSettings.JP2ConnectionName
                : MemberMappingDbSettings.JP1ConnectionName;

            InitializeComponent();

            // 按钮 / 标签 / 列头等文字的中日切换（见 Services\UiLocalization.cs）
            UiLocalization.Attach(this);

            ApplyConnectionAppearance();
            UiLocalization.SetText(lblSettingsPath, "保存位置：" + MemberMappingDbSettingsStore.SettingsFilePath);
            LoadCurrentSettings();
        }

        /// <summary>
        /// 窗口首次显示前（此时 DPI 缩放已完成）按当前文字排一次说明行 / 状态行。
        /// </summary>
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            // 语言切换时本处理器要排在 UiLocalization.Attach（构造里挂的）之后：
            // 先用新语言把文字刷完，再按新文字量换行高度
            UiText.LanguageChanged += UiText_LanguageChanged;
            LayoutWrappedLabels();
        }

        /// <summary>窗口关闭时解除语言切换的挂接。</summary>
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            UiText.LanguageChanged -= UiText_LanguageChanged;

            base.OnFormClosed(e);
        }

        /// <summary>界面语言切换了：UiLocalization 已把文字刷成新语言，这里按新文字重排。</summary>
        private void UiText_LanguageChanged(object sender, EventArgs e)
        {
            LayoutWrappedLabels();
        }

        /// <summary>
        /// 说明行（<see cref="lblHint"/>）与状态行（<see cref="lblStatus"/>）按<b>实际文字换行后的高度</b>撑开：
        /// 这两行在日语下比中文长（说明行 2 行、状态行 2 行），固定的单行 / 两行高度会把文字裁掉。
        /// 说明行变高 → 连接框与状态行一起下移；状态行变高 → 按钮下移；窗口客户区跟着变高。
        /// <para>
        /// 中文 / 日语来回切换时按<b>增量</b>增减（基线在设计器坐标经过 DPI 缩放后的第一次排版时记下），
        /// 不会越撑越高。构造里（句柄还没建）不排版：此时 DPI 缩放还没做，等 <see cref="OnLoad"/> 统一排。
        /// </para>
        /// </summary>
        private void LayoutWrappedLabels()
        {
            if (!IsHandleCreated || lblHint == null || lblStatus == null)
            {
                return;
            }

            if (!_layoutBaselineReady)
            {
                _layoutBaselineReady = true;
                _hintBaseHeight = lblHint.Height;
                _statusBaseHeight = lblStatus.Height;
                _baseClientHeight = ClientSize.Height;

                _hintFollowers = new Control[] { grpConnection, lblSettingsPath, lblStatus };
                _statusFollowers = new Control[] { btnTest, btnSave, btnCancel };
                _hintFollowerTops = CaptureTops(_hintFollowers);
                _statusFollowerTops = CaptureTops(_statusFollowers);
            }

            // 按当前宽度量出换行后的高度（Label 在 AutoSize = false 时自动换行）
            int hintExtra = Math.Max(0,
                lblHint.GetPreferredSize(new Size(lblHint.Width, 0)).Height - _hintBaseHeight);
            int statusExtra = Math.Max(0,
                lblStatus.GetPreferredSize(new Size(lblStatus.Width, 0)).Height - _statusBaseHeight);

            if (hintExtra == _hintExtra && statusExtra == _statusExtra)
            {
                return;
            }

            _hintExtra = hintExtra;
            _statusExtra = statusExtra;
            lblHint.Height = _hintBaseHeight + hintExtra;
            lblStatus.Height = _statusBaseHeight + statusExtra;

            for (int i = 0; i < _hintFollowers.Length; i++)
            {
                _hintFollowers[i].Top = _hintFollowerTops[i] + hintExtra;
            }

            for (int i = 0; i < _statusFollowers.Length; i++)
            {
                _statusFollowers[i].Top = _statusFollowerTops[i] + hintExtra + statusExtra;
            }

            ClientSize = new Size(ClientSize.Width, _baseClientHeight + hintExtra + statusExtra);
        }

        /// <summary>记下各控件的设计器基线 Top。</summary>
        private static int[] CaptureTops(Control[] controls)
        {
            int[] tops = new int[controls.Length];

            for (int i = 0; i < controls.Length; i++)
            {
                tops[i] = controls[i].Top;
            }

            return tops;
        }

        /// <summary>是否在维护 <c>connJP2</c>（部材 mapping / MSIF 库）。</summary>
        private bool IsJp2
        {
            get
            {
                return string.Equals(_connectionName, MemberMappingDbSettings.JP2ConnectionName,
                    StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>按这次维护的连接改标题 / 说明文字（同一个画面维护两个连接）。</summary>
        private void ApplyConnectionAppearance()
        {
            if (IsJp2)
            {
                UiLocalization.SetText(this, "SQL Server 接続設定 ② · MSIF（部材 mapping）");
                UiLocalization.SetText(lblTitle, "② MSIF · 数据库连接设置");
                UiLocalization.SetText(lblHint,
                    "部品基本信息【保存】时写 DL_BuhinBuzaiMapping（部材 mapping）。" +
                    "保存后下次保存部品信息时生效。");
                return;
            }

            UiLocalization.SetText(this, "SQL Server 接続設定 ① · genpin（部材名置换表）");
            UiLocalization.SetText(lblTitle, "① genpin · 数据库连接设置");
            UiLocalization.SetText(lblHint,
                "部材名置换表 T_M_MergeName / CMD 分析第 6 步 T_M_PartsMaster 用它。保存后立即生效。");
        }

        /// <summary>用当前生效的配置（环境变量 → 用户配置 → App.config → 默认值）填充控件。</summary>
        private void LoadCurrentSettings()
        {
            MemberMappingDbSettings current = MemberMappingDbSettingsStore.ResolveByName(_connectionName);

            txtServer.Text = current.Server;
            numPort.Value = current.Port;
            txtDatabase.Text = current.Database;
            txtUser.Text = current.UserId;
            txtPassword.Text = current.Password;

            if (!string.IsNullOrEmpty(MemberMappingDbSettingsStore.LastSettingsError))
            {
                ShowStatus("连接信息文件读取失败：" + MemberMappingDbSettingsStore.LastSettingsError,
                    FailedColor);
                return;
            }

            ShowStatus("当前配置来源：" + current.ConfigurationSource + Environment.NewLine +
                current.Describe(), NormalColor);
        }

        /// <summary>把界面输入读成设置对象；输入不完整时返回 null 并把原因写进 <paramref name="error"/>。</summary>
        private MemberMappingDbSettings TryCollect(out string error)
        {
            error = string.Empty;

            string server = txtServer.Text.Trim();

            if (server.Length == 0)
            {
                error = "请填写接続先（服务器名或 IP）。";
                txtServer.Focus();
                return null;
            }

            string database = txtDatabase.Text.Trim();

            if (database.Length == 0)
            {
                error = IsJp2
                    ? "请填写 DB 名（部材 mapping 用 MSIF）。"
                    : "请填写 DB 名（部材名置换表 / CMD 分析用 genpin）。";
                txtDatabase.Focus();
                return null;
            }

            string userId = txtUser.Text.Trim();

            if (userId.Length == 0)
            {
                error = "请填写登录 ID。";
                txtUser.Focus();
                return null;
            }

            return new MemberMappingDbSettings(server, (int)numPort.Value, database, userId,
                txtPassword.Text, MemberMappingDbSettings.SourceUserSettings,
                MemberMappingDbSettings.ConnectTimeoutSeconds, _connectionName);
        }

        /// <summary>【测试连接】：真的连一次库（顺带检查表是否存在），结果只显示不保存。</summary>
        private void BtnTest_Click(object sender, EventArgs e)
        {
            if (_busy)
            {
                return;
            }

            string error;
            MemberMappingDbSettings settings = TryCollect(out error);

            if (settings == null)
            {
                ShowStatus(error, FailedColor);
                return;
            }

            SetBusy(true, "正在连接 " + settings.DescribeTarget() + " ...");

            bool success = false;
            string message = string.Empty;

            try
            {
                success = IsJp2
                    ? BuhinBuzaiMappingRepository.TestConnection(settings, out message)
                    : MemberNameReplacementRepository.TestConnection(settings, out message);
            }
            finally
            {
                SetBusy(false, null);
            }

            ShowStatus(message, success ? Color.FromArgb(46, 125, 50) : FailedColor);
            ShowMessage(message, success ? "连接测试" : "连接测试（失败）",
                MessageBoxButtons.OK, success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }

        /// <summary>统一弹窗：标题 / 正文都按当前语言翻译（正文里的动态部分由对照表的模板匹配处理）。</summary>
        private DialogResult ShowMessage(string message, string caption,
            MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            return MessageBox.Show(this, UiText.Translate(message), UiText.T(caption), buttons, icon);
        }

        /// <summary>
        /// 【保存】：写入用户配置文件里这次维护的连接（<c>connJP1</c> / <c>connJP2</c> 分节）。
        /// <c>connJP1</c> 保存后还会让置换表缓存用新连接重新读一次。
        /// </summary>
        private void BtnSave_Click(object sender, EventArgs e)
        {
            if (_busy)
            {
                return;
            }

            string error;
            MemberMappingDbSettings settings = TryCollect(out error);

            if (settings == null)
            {
                ShowStatus(error, FailedColor);
                return;
            }

            SetBusy(true, "正在保存连接设置...");

            string saveError = string.Empty;
            bool saved = false;

            try
            {
                saved = MemberMappingDbSettingsStore.Save(settings, _connectionName, out saveError);
            }
            finally
            {
                SetBusy(false, null);
            }

            if (!saved)
            {
                ShowStatus("保存失败：" + saveError, FailedColor);
                ShowMessage("保存失败：" + saveError, "连接设置",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // connJP1 = 部材名置换表：让内存里的置换表立刻按新连接重读（分析时马上用新规则）。
            // connJP2 只在保存部品基本信息时用到（那时按 ResolveJp2() 现取），这里不需要预读。
            if (!IsJp2)
            {
                MemberNameReplacementCatalog.Reload();
            }

            DialogResult = DialogResult.OK;
            Close();
        }

        /// <summary>【取消】：不改动已保存的连接信息。</summary>
        private void BtnCancel_Click(object sender, EventArgs e)
        {
            if (_busy)
            {
                return;
            }

            DialogResult = DialogResult.Cancel;
            Close();
        }

        /// <summary>「显示密码」勾选切换。</summary>
        private void ChkShowPassword_CheckedChanged(object sender, EventArgs e)
        {
            txtPassword.UseSystemPasswordChar = !chkShowPassword.Checked;
        }

        /// <summary>锁定 / 解锁输入控件（连接 / 保存期间防止重复点击）。</summary>
        private void SetBusy(bool busy, string status)
        {
            _busy = busy;
            UseWaitCursor = busy;

            grpConnection.Enabled = !busy;
            btnTest.Enabled = !busy;
            btnSave.Enabled = !busy;
            btnCancel.Enabled = !busy;
            UiLocalization.SetText(btnTest, busy ? "连接中..." : "测试连接");

            if (!string.IsNullOrEmpty(status))
            {
                ShowStatus(status, BusyColor);
            }
        }

        /// <summary>更新状态栏文字。</summary>
        private void ShowStatus(string message, Color color)
        {
            lblStatus.ForeColor = color;
            UiLocalization.SetText(lblStatus, message);

            // 状态文字变了（换行行数会变）：按新文字重新撑开状态行
            LayoutWrappedLabels();
        }

        /// <summary>连接进行中不允许关闭窗口（避免回调访问已释放的控件）。</summary>
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_busy)
            {
                e.Cancel = true;
                ShowStatus("正在连接数据库，请稍候...", BusyColor);
                return;
            }

            base.OnFormClosing(e);
        }
    }
}
