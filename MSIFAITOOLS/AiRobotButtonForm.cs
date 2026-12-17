using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MSIFAITOOLS.Services;

namespace MSIFAITOOLS
{
    /// <summary>
    /// 悬浮在屏幕最前端的「AI 机器人」小图标（无边框的圆形窗口）。
    /// <para>
    /// <b>一直保持在最前端</b>：<see cref="Form.TopMost"/> + <c>WS_EX_TOOLWINDOW</c> ——
    /// 盖在任何程序（包括本程序自己的画面）之上，但不占任务栏、不进 Alt+Tab。
    /// 主画面最小化 / 被别的程序挡住时它仍然看得见。
    /// </para>
    /// <para>
    /// <b>单击 = 把主画面弹到最前</b>（<see cref="BringMainWindowToFront"/>）：最小化的先还原
    /// （最大化时仍还原成最大化），再 <c>SetForegroundWindow</c>；被 Windows 前台锁挡住时
    /// 短暂切换一次 <see cref="Form.TopMost"/> 顶到最前。
    /// </para>
    /// <para>
    /// <b>按住可拖动</b>：按下后移动超过 4 像素才算拖动（手抖一下不会被当成拖动，
    /// 松开时照样算单击）；拖到屏幕边缘时自动收进工作区（避开任务栏）。
    /// </para>
    /// <para>
    /// <b>右键 = 菜单「打开 AI 对话面板」/「退出程序」</b>：「打开 AI 对话面板」以主画面当前选择的
    /// 文件夹为对话对象，打开 <see cref="AiChatForm"/>（没选文件夹 / 文件夹不存在时先把主画面弹到最前并弹提示）；
    /// 「退出程序」关掉主画面（<c>Application.Run(mainForm)</c> 随之结束、
    /// 图标自己也会关闭）。退出前先问一次<b>部品基本信息画面</b>有没有未保存的修改
    /// （见 <see cref="PartBasicInfoForm.ConfirmBeforeExit"/>），选「取消」就不退出。
    /// 菜单文字中日双语，随界面语言刷新（<see cref="UpdateContextMenuText"/>）。
    /// </para>
    /// <para>
    /// <b>显示时不抢焦点</b>：<see cref="ShowWithoutActivation"/> —— 程序启动时图标自己冒出来，
    /// 不会把焦点从主画面抢走；单击时焦点直接交给主画面（见 <see cref="BringMainWindowToFront"/>）。
    /// 鼠标悬停变亮、按下变深，提示文字按中日双语（<see cref="UiText.P"/>，语言切换后立即刷新）。
    /// </para>
    /// <para>
    /// 图标是<b>代码自绘</b>（蓝色圆形底 + 白色机器人头 + 天线），没有图片资源、
    /// 也不依赖 Designer：换 DPI / 换尺寸时整只机器人等比缩放（见 <see cref="DrawRobot"/>）。
    /// 由 <c>Program.Main</c> 在显示主画面之前创建；主画面关闭时自动跟着关闭
    /// （<see cref="MainForm_FormClosed"/>），Alt+F4 等用户关闭一律忽略（要「一直」留在最前）。
    /// </para>
    /// </summary>
    internal sealed class AiRobotButtonForm : Form
    {
        /// <summary><c>SW_RESTORE</c>：还原最小化的窗口（最大化状态被最小化的 → 还原成最大化）。</summary>
        private const int SwRestore = 9;

        /// <summary><c>WS_EX_TOOLWINDOW</c>：不显示在任务栏 / Alt+Tab 里。</summary>
        private const int WsExToolWindow = 0x00000080;

        /// <summary>圆形图标的直径（96 DPI 下的像素；实际尺寸 = 本值 × DPI 缩放）。</summary>
        private const float BaseSize = 58f;

        /// <summary>首次显示时离屏幕工作区右下角的距离（96 DPI 下的像素，实际按 DPI 缩放）。</summary>
        private const float DefaultMargin = 24f;

        /// <summary>判断「是拖动还是手抖」的位移阈值（96 DPI 下的像素，实际按 DPI 缩放）。</summary>
        private const float DragThreshold = 4f;

        /// <summary>窗口是否最小化。</summary>
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr hWnd);

        /// <summary>异步还原 / 显示窗口（不等待，避免卡住本进程）。</summary>
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

        /// <summary>把窗口放到最前并给它焦点。</summary>
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        /// <summary>要操作的主画面（关闭本图标时解除事件挂接）。</summary>
        private readonly Form _mainForm;

        /// <summary>鼠标悬停提示（中文 / 日本語，见 <see cref="UpdateToolTipText"/>）。</summary>
        private readonly ToolTip _toolTip = new ToolTip();

        /// <summary>
        /// 右键菜单（通过 <see cref="Form.ContextMenuStrip"/> 关联到本窗口，右键自动弹出）：
        /// 「打开 AI 对话面板」+ 分隔线 +「退出程序」（见 <see cref="InitializeContextMenu"/>）。
        /// </summary>
        private readonly ContextMenuStrip _contextMenu = new ContextMenuStrip();

        /// <summary>右键菜单的「打开 AI 对话面板」项（文字在 <see cref="UpdateContextMenuText"/> 里按语言设置）。</summary>
        private ToolStripMenuItem _menuChat;

        /// <summary>右键菜单的「退出程序」项（文字在 <see cref="UpdateContextMenuText"/> 里按语言设置）。</summary>
        private ToolStripMenuItem _menuExit;

        /// <summary>是否允许真正关闭（只有主画面关闭时才置 true；其余关闭请求一律忽略）。</summary>
        private bool _allowClose;

        /// <summary>是否已经摆过默认位置（只在第一次显示时摆）。</summary>
        private bool _placed;

        /// <summary>鼠标是否停在图标上（悬停时变亮）。</summary>
        private bool _hover;

        /// <summary>左键是否按下（按下时颜色变深，并进入「单击 / 拖动」判定）。</summary>
        private bool _pressed;

        /// <summary>这次按下是否已经变成了拖动（<c>true</c> = 松开时不触发「回到主画面」）。</summary>
        private bool _dragMoved;

        /// <summary>按下时的鼠标屏幕坐标（算拖动位移用）。</summary>
        private Point _dragStartScreen;

        /// <summary>按下时窗口的位置（算拖动后的新位置用）。</summary>
        private Point _dragStartLocation;

        /// <summary>当前 DPI 缩放倍数（96 DPI = 1）。</summary>
        private float _scale = 1f;

        /// <summary>
        /// 创建悬浮的「AI 机器人」图标（还没显示；由调用方 <see cref="Form.Show()"/>）。
        /// </summary>
        /// <param name="mainForm">
        /// 主画面（<see cref="Form1"/>）。单击图标时把它还原 / 置前；它关闭时本图标一起关闭。
        /// 为 <c>null</c> 时单击图标什么都不做。
        /// </param>
        public AiRobotButtonForm(Form mainForm)
        {
            _mainForm = mainForm;

            AutoScaleMode = AutoScaleMode.None;
            // 圆形区域以外的部分不显示（见 UpdateWindowRegion），这个底色只在窗口刚创建的一瞬可能露出
            BackColor = Color.FromArgb(21, 101, 192);
            Cursor = Cursors.Hand;
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Text = UiText.P("AI 机器人", "AI ロボット");
            TopMost = true;

            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer, true);
            UpdateStyles();

            _toolTip.InitialDelay = 400;
            _toolTip.AutoPopDelay = 8000;
            _toolTip.ReshowDelay = 100;
            _toolTip.ShowAlways = true;
            UpdateToolTipText();

            // 右键菜单：「打开 AI 对话面板」+「退出程序」（右键自动弹出）
            InitializeContextMenu();

            // 中日切换后提示文字 / 菜单文字跟着换（图标本身不显示文字）
            UiText.LanguageChanged += UiText_LanguageChanged;

            if (_mainForm != null)
            {
                _mainForm.FormClosed += MainForm_FormClosed;
            }
        }

        /// <summary>显示时不激活本窗口（程序启动时图标自己冒出来，不会把焦点从主画面抢走）。</summary>
        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        /// <summary>
        /// 加 <c>WS_EX_TOOLWINDOW</c>（不进任务栏 / Alt+Tab）。
        /// 「一直在最前」由 <see cref="Form.TopMost"/> 负责（= <c>WS_EX_TOPMOST</c>）。
        /// <para>
        /// <b>不加</b> <c>WS_EX_NOACTIVATE</c>：本窗口要能被激活，按住拖动时 <c>SetCapture</c> 才会成功
        /// （Windows 只让前台窗口抓鼠标，否则鼠标一离开这个小圆就收不到 <c>MouseMove</c>，
        /// 拖动就断了）。单击时本窗口会被激活一瞬，随后立刻把焦点交给主画面 —— 画面上看不出区别。
        /// </para>
        /// </summary>
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams createParams = base.CreateParams;
                createParams.ExStyle |= WsExToolWindow;

                return createParams;
            }
        }

        /// <summary>显示出来之前：按当前 DPI 定尺寸（<see cref="ApplyDeviceScale"/>）、把圆形区域应用上。</summary>
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            ApplyDeviceScale();
            UpdateToolTipText();

            // 首次定位放在这里（不用等 OnShown）：位置一开始就是对的，不会先在屏幕左上角闪一下
            if (!_placed)
            {
                _placed = true;
                PlaceAtDefaultPosition();
            }
        }

        /// <summary>窗口大小变了（含 DPI 缩放）→ 圆形区域跟着重算。</summary>
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);

            UpdateWindowRegion();
        }

        /// <summary>拖到别的显示器（DPI 不同）时按新 DPI 重新定尺寸，并收进那块屏幕的工作区。</summary>
        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);

            ApplyDeviceScale();
            KeepInsideWorkingArea();
        }

        /// <summary>
        /// 按当前 DPI 定图标尺寸：96 DPI = <see cref="BaseSize"/> 像素，150% = 87 像素……
        /// 同时刷新圆形区域（窗口不是正方形 / 尺寸变了都要重算）。
        /// </summary>
        private void ApplyDeviceScale()
        {
            float scale = DeviceDpi / 96f;

            if (scale <= 0f)
            {
                scale = 1f;
            }

            _scale = scale;

            int side = (int)Math.Round(BaseSize * scale);

            if (side < 24)
            {
                side = 24;
            }

            if (ClientSize.Width != side || ClientSize.Height != side)
            {
                ClientSize = new Size(side, side);
            }
            else
            {
                UpdateWindowRegion();
            }
        }

        /// <summary>
        /// 把窗口裁成圆形（无边框窗口的「圆按钮」外观）：区域外的部分根本不是窗口，
        /// 桌面上看到的就是一个圆，而不是带底色的方块。
        /// </summary>
        private void UpdateWindowRegion()
        {
            int width = ClientSize.Width;
            int height = ClientSize.Height;

            if (width <= 0 || height <= 0)
            {
                return;
            }

            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddEllipse(0, 0, width, height);

                System.Drawing.Region previous = Region;

                Region = new System.Drawing.Region(path);

                if (previous != null)
                {
                    previous.Dispose();
                }
            }
        }

        /// <summary>鼠标悬停提示：中日双语（跟随界面语言）。</summary>
        private void UpdateToolTipText()
        {
            _toolTip.SetToolTip(this, UiText.P(
                "AI 机器人：单击把主画面放到最前（按住可拖到别处；右键可打开 AI 对话面板 / 退出程序）",
                "AI ロボット：クリックでメイン画面を最前面へ（押したままドラッグで移動できます。右クリックで AI 会話パネルを開く / アプリを終了）"));
        }

        /// <summary>界面语言切换后刷新悬停提示 / 菜单文字（图标本身不显示文字）。</summary>
        private void UiText_LanguageChanged(object sender, EventArgs e)
        {
            if (IsDisposed)
            {
                return;
            }

            UpdateToolTipText();
            UpdateContextMenuText();
        }

        /// <summary>
        /// 右键菜单：<c>ContextMenuStrip</c> 关联到本窗口后，右键（或键盘菜单键）自动弹出。
        /// 「打开 AI 对话面板」（<see cref="MenuChat_Click"/>）+ 分隔线 +「退出程序」（<see cref="MenuExit_Click"/>）。
        /// </summary>
        private void InitializeContextMenu()
        {
            // 只有文字，不显示图标栏（左边不留空白）
            _contextMenu.ShowImageMargin = false;

            _menuChat = new ToolStripMenuItem();
            _menuChat.Click += MenuChat_Click;
            _contextMenu.Items.Add(_menuChat);
            _contextMenu.Items.Add(new ToolStripSeparator());

            _menuExit = new ToolStripMenuItem();
            _menuExit.Click += MenuExit_Click;
            _contextMenu.Items.Add(_menuExit);

            // 每次弹出前按当前语言刷新文字（中日切换后不用重建菜单）
            _contextMenu.Opening += ContextMenu_Opening;

            UpdateContextMenuText();
            ContextMenuStrip = _contextMenu;
        }

        /// <summary>菜单文字：中日双语（跟随界面语言）。</summary>
        private void UpdateContextMenuText()
        {
            if (_menuChat != null)
            {
                _menuChat.Text = UiText.P("打开 AI 对话面板（当前文件夹）", "AI 会話パネルを開く（現在のフォルダー）");
            }

            if (_menuExit != null)
            {
                _menuExit.Text = UiText.P("退出程序", "アプリを終了");
            }
        }

        /// <summary>
        /// 右键菜单「打开 AI 对话面板」：对话对象 = 主画面当前选择的文件夹。
        /// 没选文件夹 / 文件夹不存在时，先把主画面弹到最前并弹提示。
        /// </summary>
        private void MenuChat_Click(object sender, EventArgs e)
        {
            Form1 main = _mainForm as Form1;

            if (main == null || main.IsDisposed)
            {
                return;
            }

            string folder = main.SelectedFolderPath ?? string.Empty;

            if (folder.Length == 0)
            {
                BringMainWindowToFront();
                MessageBox.Show(main,
                    UiText.P(
                        "请先在主画面选择要对话的文件夹（PDF 文件夹）。",
                        "先にメイン画面で会話対象のフォルダー（PDF フォルダー）を選択してください。"),
                    UiText.P("AI 对话", "AI 会話"),
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            if (!System.IO.Directory.Exists(folder))
            {
                BringMainWindowToFront();
                MessageBox.Show(main,
                    UiText.P(
                        "当前选择的文件夹不存在或无法访问：" + folder,
                        "選択中のフォルダーが存在しないか、アクセスできません：" + folder),
                    UiText.P("AI 对话", "AI 会話"),
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            AiChatForm.ShowPanel(main);
        }

        /// <summary>右键菜单弹出前：按当前语言刷新文字（菜单可能是在别的程序前台时弹出的）。</summary>
        private void ContextMenu_Opening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            UpdateContextMenuText();
        }

        /// <summary>右键菜单「退出程序」：确认未保存的修改后退出程序（见 <see cref="ExitApplication"/>）。</summary>
        private void MenuExit_Click(object sender, EventArgs e)
        {
            ExitApplication();
        }

        /// <summary>
        /// 退出程序：关掉主画面（<c>Application.Run(mainForm)</c> 随之结束，本图标也跟着关闭）。
        /// <para>
        /// <b>先问一次部品基本信息画面有没有未保存的修改</b>：不先问的话要等主画面关掉之后
        /// 部品信息画面才弹确认框 —— 那时主画面已经没了，用户点「取消」也没地方可留。
        /// 用户选「取消」直接中止（主画面不关）。
        /// </para>
        /// <para>
        /// 问之前先把主画面弹到最前（最小化的也还原）：这样「未保存」的确认框和主画面在一起，
        /// 不会被别的窗口挡住。主画面已经不在了（或关闭出错）时用 <see cref="Application.Exit"/> 兜底。
        /// </para>
        /// </summary>
        private void ExitApplication()
        {
            // 先把主画面弹到最前（最小化的还原）：后面的「未保存」确认框和主画面在一起，不会被别的窗口挡住
            BringMainWindowToFront();

            PartBasicInfoForm partInfo = PartBasicInfoForm.FindOpenInstance();

            if (partInfo != null && !partInfo.IsDisposed && !partInfo.ConfirmBeforeExit())
            {
                return;
            }

            Form main = _mainForm;

            if (main != null && !main.IsDisposed)
            {
                try
                {
                    main.Close();

                    return;
                }
                catch (Exception)
                {
                    // 主画面关闭失败：用 Application.Exit 兜底
                }
            }

            Application.Exit();
        }

        /// <summary>
        /// 第一次显示时的位置：主画面所在屏幕的<b>工作区右下角</b>（避开任务栏），
        /// 距右边 / 下边各 <see cref="DefaultMargin"/> 像素（按 DPI 缩放）。
        /// </summary>
        private void PlaceAtDefaultPosition()
        {
            Rectangle area = GetTargetWorkingArea();
            int margin = (int)Math.Round(DefaultMargin * _scale);

            Location = new Point(
                area.Right - Width - margin,
                area.Bottom - Height - margin);
        }

        /// <summary>
        /// 取主画面所在的屏幕工作区；主画面还没显示时用<b>鼠标所在的屏幕</b>
        /// （<see cref="Form1"/> 的 <c>StartPosition = CenterScreen</c> 也是按它居中的）。
        /// </summary>
        private Rectangle GetTargetWorkingArea()
        {
            try
            {
                Form main = _mainForm;

                if (main != null && !main.IsDisposed && main.IsHandleCreated && main.Visible)
                {
                    return Screen.FromControl(main).WorkingArea;
                }
            }
            catch (Exception)
            {
                // 取不到屏幕信息：退回鼠标所在屏幕
            }

            // 注意：类内有 Control.Cursor 属性，同名会遮住 Cursor 类型，所以这里写全名
            return Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        }

        /// <summary>把窗口收进所在屏幕的工作区（拖动到边缘时不让它被任务栏 / 屏幕边切掉）。</summary>
        private void KeepInsideWorkingArea()
        {
            try
            {
                Rectangle area = Screen.FromControl(this).WorkingArea;
                int x = Math.Max(area.Left, Math.Min(Location.X, area.Right - Width));
                int y = Math.Max(area.Top, Math.Min(Location.Y, area.Bottom - Height));

                if (x != Location.X || y != Location.Y)
                {
                    Location = new Point(x, y);
                }
            }
            catch (Exception)
            {
                // 屏幕信息取不到：保持当前位置
            }
        }

        /// <summary>
        /// 自绘整个图标：蓝色渐变圆 + 白色外圈 + 机器人（天线 / 头 / 眼睛 / 嘴）。
        /// 悬停时底色变亮、外圈变亮；按下时变深并整体下移一点（有「按下去」的手感）。
        /// </summary>
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            Graphics graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float unit = Math.Min(ClientSize.Width, ClientSize.Height);

            if (unit < 8f)
            {
                return;
            }

            RectangleF circleBounds = new RectangleF(1f, 1f, unit - 2f, unit - 2f);

            Color topColor = _pressed
                ? Color.FromArgb(24, 108, 200)
                : _hover ? Color.FromArgb(66, 166, 255) : Color.FromArgb(48, 141, 245);
            Color bottomColor = _pressed
                ? Color.FromArgb(13, 71, 161)
                : Color.FromArgb(21, 101, 192);

            using (GraphicsPath circle = new GraphicsPath())
            {
                circle.AddEllipse(circleBounds);

                using (LinearGradientBrush backgroundBrush =
                    new LinearGradientBrush(circleBounds, topColor, bottomColor, 90f))
                {
                    graphics.FillPath(backgroundBrush, circle);
                }

                // 内圈高光：看着像一颗真的按钮
                int glowAlpha = _hover ? 120 : 60;

                using (Pen glowPen = new Pen(Color.FromArgb(glowAlpha, 255, 255, 255), unit * 0.03f))
                {
                    graphics.DrawEllipse(glowPen, unit * 0.085f, unit * 0.085f, unit * 0.83f, unit * 0.83f);
                }

                // 外圈白边：放在深色 / 浅色背景上都看得清
                using (Pen borderPen = new Pen(Color.FromArgb(235, 255, 255, 255), unit * 0.035f))
                {
                    graphics.DrawPath(borderPen, circle);
                }
            }

            DrawRobot(graphics, unit, _pressed ? unit * 0.02f : 0f);
        }

        /// <summary>
        /// 画机器人：所有坐标都按窗口边长 <paramref name="unit"/> 的比例算 →
        /// 换 DPI / 换尺寸时整只机器人等比缩放，不用维护两套坐标。
        /// <para>对话窗口（<see cref="AiChatForm"/>）的头像也共用这段画法，所以是 internal。</para>
        /// </summary>
        /// <param name="graphics">绘图对象（已经在 <see cref="OnPaint"/> 里设好抗锯齿）。</param>
        /// <param name="unit">图标边长（像素）。</param>
        /// <param name="offsetY">整体纵向偏移（按下时往下挪一点）。</param>
        internal static void DrawRobot(Graphics graphics, float unit, float offsetY)
        {
            float centerX = unit / 2f;
            float headLeft = unit * 0.18f;
            float headTop = unit * 0.285f + offsetY;
            float headWidth = unit * 0.64f;
            float headHeight = unit * 0.44f;

            // ① 天线（从头的中缝往上）+ 顶端的小灯
            using (Pen antennaPen = new Pen(Color.FromArgb(235, 245, 255), unit * 0.045f))
            {
                antennaPen.StartCap = LineCap.Round;
                antennaPen.EndCap = LineCap.Round;
                graphics.DrawLine(antennaPen, centerX, headTop + unit * 0.01f, centerX, unit * 0.215f + offsetY);
            }

            using (SolidBrush bulbBrush = new SolidBrush(Color.FromArgb(255, 213, 79)))
            {
                float bulbRadius = unit * 0.055f;

                graphics.FillEllipse(bulbBrush,
                    centerX - bulbRadius, unit * 0.185f + offsetY - bulbRadius,
                    bulbRadius * 2f, bulbRadius * 2f);
            }

            // ② 两边的「耳朵」
            using (SolidBrush earBrush = new SolidBrush(Color.FromArgb(219, 238, 255)))
            using (GraphicsPath leftEar = CreateRoundedRectangle(
                new RectangleF(unit * 0.085f, unit * 0.425f + offsetY, unit * 0.085f, unit * 0.16f), unit * 0.03f))
            using (GraphicsPath rightEar = CreateRoundedRectangle(
                new RectangleF(unit * 0.83f, unit * 0.425f + offsetY, unit * 0.085f, unit * 0.16f), unit * 0.03f))
            {
                graphics.FillPath(earBrush, leftEar);
                graphics.FillPath(earBrush, rightEar);
            }

            // ③ 头（先画一层很淡的投影，再盖白色圆角方块）
            using (GraphicsPath headShadow = CreateRoundedRectangle(
                new RectangleF(headLeft, headTop + unit * 0.015f, headWidth, headHeight), unit * 0.12f))
            using (SolidBrush shadowBrush = new SolidBrush(Color.FromArgb(45, 0, 0, 0)))
            {
                graphics.FillPath(shadowBrush, headShadow);
            }

            using (GraphicsPath head = CreateRoundedRectangle(
                new RectangleF(headLeft, headTop, headWidth, headHeight), unit * 0.12f))
            using (SolidBrush headBrush = new SolidBrush(Color.FromArgb(248, 252, 255)))
            {
                graphics.FillPath(headBrush, head);
            }

            // ④ 眼睛（深蓝圆点 + 一个白色小高光，看着有神）
            float eyeRadius = unit * 0.062f;
            float eyeOffsetX = unit * 0.145f;
            float eyeY = unit * 0.475f + offsetY;

            using (SolidBrush eyeBrush = new SolidBrush(Color.FromArgb(22, 50, 79)))
            {
                graphics.FillEllipse(eyeBrush,
                    centerX - eyeOffsetX - eyeRadius, eyeY - eyeRadius, eyeRadius * 2f, eyeRadius * 2f);
                graphics.FillEllipse(eyeBrush,
                    centerX + eyeOffsetX - eyeRadius, eyeY - eyeRadius, eyeRadius * 2f, eyeRadius * 2f);
            }

            using (SolidBrush glintBrush = new SolidBrush(Color.White))
            {
                float glintRadius = unit * 0.019f;
                float glintOffsetX = unit * 0.012f;
                float glintOffsetY = unit * 0.018f;

                graphics.FillEllipse(glintBrush,
                    centerX - eyeOffsetX - glintRadius - glintOffsetX, eyeY - glintRadius - glintOffsetY,
                    glintRadius * 2f, glintRadius * 2f);
                graphics.FillEllipse(glintBrush,
                    centerX + eyeOffsetX - glintRadius - glintOffsetX, eyeY - glintRadius - glintOffsetY,
                    glintRadius * 2f, glintRadius * 2f);
            }

            // ⑤ 嘴（一条圆角短横）
            using (GraphicsPath mouth = CreateRoundedRectangle(
                new RectangleF(centerX - unit * 0.085f, unit * 0.60f + offsetY, unit * 0.17f, unit * 0.045f),
                unit * 0.0225f))
            using (SolidBrush mouthBrush = new SolidBrush(Color.FromArgb(22, 50, 79)))
            {
                graphics.FillPath(mouthBrush, mouth);
            }
        }

        /// <summary>圆角矩形路径（半径 &gt; 0 时画圆角，否则就是普通矩形）。</summary>
        /// <param name="bounds">矩形（像素）。</param>
        /// <param name="radius">圆角半径（像素）。</param>
        private static GraphicsPath CreateRoundedRectangle(RectangleF bounds, float radius)
        {
            GraphicsPath path = new GraphicsPath();

            if (radius <= 0f || bounds.Width <= 0f || bounds.Height <= 0f)
            {
                path.AddRectangle(bounds);

                return path;
            }

            float diameter = Math.Min(radius * 2f, Math.Min(bounds.Width, bounds.Height));

            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180f, 90f);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270f, 90f);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0f, 90f);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90f, 90f);
            path.CloseFigure();

            return path;
        }

        /// <summary>鼠标进入：变亮（提示「可以点」）。</summary>
        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);

            if (!_hover)
            {
                _hover = true;
                Invalidate();
            }
        }

        /// <summary>鼠标离开：恢复原色（正在拖动时不处理，拖动中鼠标移出图标是正常的）。</summary>
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);

            if (!_hover || _pressed)
            {
                return;
            }

            _hover = false;
            Invalidate();
        }

        /// <summary>
        /// 左键按下：开始「单击 / 拖动」判定（记下鼠标与窗口的起点位置），颜色变深。
        /// 右键不在这里处理 —— 由 <see cref="Form.ContextMenuStrip"/>（「退出程序」菜单）弹出菜单。
        /// </summary>
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);

            if (e.Button != MouseButtons.Left)
            {
                return;
            }

            _pressed = true;
            _dragMoved = false;
            _dragStartScreen = PointToScreen(e.Location);
            _dragStartLocation = Location;

            // 显式抓鼠标：拖动时鼠标移出图标（很快）也继续收到 MouseMove / MouseUp
            try
            {
                Capture = true;
            }
            catch (Exception)
            {
                // 极端情况（系统拒绝抓鼠标）：拖动只能在图标范围内生效，不影响单击
            }

            Invalidate();
        }

        /// <summary>
        /// 按住左键移动：位移超过阈值（<see cref="DragThreshold"/>，按 DPI 缩放）才开始拖窗口，
        /// 免得手抖一下就把「单击」变成「拖动」。
        /// </summary>
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (!_pressed)
            {
                return;
            }

            Point current = PointToScreen(e.Location);
            int deltaX = current.X - _dragStartScreen.X;
            int deltaY = current.Y - _dragStartScreen.Y;

            if (!_dragMoved)
            {
                int threshold = Math.Max(1, (int)Math.Round(DragThreshold * _scale));

                if (Math.Abs(deltaX) < threshold && Math.Abs(deltaY) < threshold)
                {
                    return;
                }

                _dragMoved = true;
            }

            Location = new Point(_dragStartLocation.X + deltaX, _dragStartLocation.Y + deltaY);
        }

        /// <summary>
        /// 左键松开：没拖动过 = 单击 → 把主画面弹到最前（<see cref="BringMainWindowToFront"/>）；
        /// 拖动过 → 只把图标收进屏幕工作区，不动主画面。
        /// </summary>
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);

            if (e.Button != MouseButtons.Left || !_pressed)
            {
                return;
            }

            bool wasClick = !_dragMoved;

            _pressed = false;
            _dragMoved = false;

            if (Capture)
            {
                Capture = false;
            }

            // 松手时鼠标可能已经在图标外面（拖完 / 按住移开了）：按实际位置恢复悬停状态，
            // 否则图标会一直亮着
            if (!ClientRectangle.Contains(PointToClient(MousePosition)))
            {
                _hover = false;
            }

            Invalidate();

            if (wasClick)
            {
                BringMainWindowToFront();
            }
            else
            {
                KeepInsideWorkingArea();
            }
        }

        /// <summary>
        /// 把主画面弹出来并放到最前：最小化的先还原（最大化状态被最小化的仍还原成最大化），
        /// 然后 <see cref="Form.Activate"/> + <c>SetForegroundWindow</c>。
        /// <para>
        /// 别的程序正在前台时，Windows 的前台锁（foreground lock）可能让 <c>SetForegroundWindow</c>
        /// 失败（只闪一下任务栏按钮）：这时短暂打开一次 <see cref="Form.TopMost"/> 把窗口顶上来，
        /// 再恢复原来的非 TopMost 状态。本图标自己是 TopMost，点击后仍然浮在主画面之上。
        /// </para>
        /// </summary>
        private void BringMainWindowToFront()
        {
            Form main = _mainForm;

            if (main == null || main.IsDisposed)
            {
                return;
            }

            try
            {
                IntPtr handle = main.Handle;

                if (!main.Visible)
                {
                    main.Show();
                }

                if (IsIconic(handle))
                {
                    ShowWindowAsync(handle, SwRestore);
                }

                main.Activate();
                main.BringToFront();

                if (!SetForegroundWindow(handle))
                {
                    main.TopMost = true;
                    main.TopMost = false;
                    main.Activate();
                }
            }
            catch (Exception)
            {
                // 主画面正在关闭 / 句柄已失效：点了没反应，不弹提示
            }
        }

        /// <summary>
        /// 只允许「主画面关闭 / 程序退出」把本图标关掉；Alt+F4 等用户关闭一律忽略 ——
        /// 这个图标要一直留在屏幕最前端（<see cref="MainForm_FormClosed"/> 是唯一的正常关闭路径）。
        /// </summary>
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;

                return;
            }

            base.OnFormClosing(e);
        }

        /// <summary>主画面关闭了：本图标跟着关闭（否则主画面没了，点它也没有意义）。</summary>
        private void MainForm_FormClosed(object sender, FormClosedEventArgs e)
        {
            _allowClose = true;

            try
            {
                Close();
            }
            catch (Exception)
            {
                // 已经在关闭中：忽略
            }
        }

        /// <summary>释放：解除事件挂接、释放提示框与圆形区域（避免留下 GDI 句柄）。</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                UiText.LanguageChanged -= UiText_LanguageChanged;

                if (_mainForm != null)
                {
                    _mainForm.FormClosed -= MainForm_FormClosed;
                }

                _toolTip.Dispose();
                _contextMenu.Dispose();

                System.Drawing.Region previous = Region;

                if (previous != null)
                {
                    Region = null;
                    previous.Dispose();
                }
            }

            base.Dispose(disposing);
        }
    }
}
