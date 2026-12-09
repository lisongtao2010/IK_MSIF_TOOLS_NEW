using System;
using System.Drawing;
using System.Windows.Forms;
using MSIFAITOOLS.Services;

namespace MSIFAITOOLS
{
    /// <summary>
    /// PDF 预览窗口的【帮助】画面：把工具栏上每个按钮和画面上的鼠标 / 快捷键操作列成一览，
    /// 说明各自的作用（中文 / 日本語）。
    /// <para>
    /// 由预览窗口工具栏右端的「?」按钮（<c>btnHelp</c> → <see cref="PdfPreviewForm"/> 的
    /// <c>BtnHelp_Click</c>）以<b>模态</b>方式打开，点【关闭】或按 Esc 返回；
    /// 只读说明，不改预览窗口当前页 / 缩放 / 选择。
    /// </para>
    /// <para>
    /// 界面用代码建（没有 Designer）：内容是固定的一张「操作 → 说明」表，自绘比每行放两个 Label 更省事，
    /// 也不受 <c>AutoSize</c> 换行规则的限制；窗口拉宽 / 拉高时按新宽度重新测量，行高自动适应。
    /// 配色沿用预览窗口的浅色扁平主题（白底 / 深蓝灰字 / 浅灰分隔线），见 <c>PdfPreviewForm.Style.cs</c>。
    /// </para>
    /// <para>
    /// 说明文字和操作名都成对写在 <see cref="CreateSections"/> 里（中文一份、日本語一份，只在本画面出现），
    /// 所以直接用 <see cref="UiText.P"/> 取当前语言，不再往 <c>UiText.Japanese.cs</c> 的对照表里加条目。
    /// 操作名（按钮文字 / 快捷键）跟画面上完全一致，但**跟着界面语言变**：中文模式用工具栏的中文写法，日本語模式用工具栏的日文写法
    /// （例：中文「↔ 适合宽度」/ 日本語「↔ 幅に合わせる」），用户能照着一行一行对上画面。
    /// </para>
    /// </summary>
    internal sealed class PdfPreviewHelpForm : Form
    {
        // ───────────────────── 配色（与 PdfPreviewForm.Style.cs 是同一套浅色扁平主题） ─────────────────────

        /// <summary>内容区底色（白纸）。</summary>
        private static readonly Color HelpBackColor = Color.FromArgb(255, 255, 255);

        /// <summary>分组标题色（强调蓝，与预览窗口开关按钮的选中色一致）。</summary>
        private static readonly Color HelpSectionColor = Color.FromArgb(9, 82, 156);

        /// <summary>操作名（左侧一列）的文字色（深蓝灰）。</summary>
        private static readonly Color HelpNameColor = Color.FromArgb(45, 62, 80);

        /// <summary>说明文字色（中灰，比操作名淡，层次分明）。</summary>
        private static readonly Color HelpTextColor = Color.FromArgb(104, 118, 133);

        /// <summary>底部提示行的文字色（更淡）。</summary>
        private static readonly Color HelpNoteColor = Color.FromArgb(150, 162, 176);

        /// <summary>分组标题右侧延长线的颜色。</summary>
        private static readonly Color HelpDividerColor = Color.FromArgb(226, 232, 240);

        /// <summary>表格里隔行的浅色底（让一行一行看得清，不会糊成一片）。</summary>
        private static readonly Color HelpRowStripeColor = Color.FromArgb(246, 249, 252);

        /// <summary>底部按钮条的底色（与预览窗口状态栏同色）。</summary>
        private static readonly Color HelpFooterColor = Color.FromArgb(250, 251, 253);

        /// <summary>【关闭】按钮边框色（与预览窗口按钮一致）。</summary>
        private static readonly Color HelpButtonBorderColor = Color.FromArgb(208, 217, 228);

        /// <summary>【关闭】按钮悬停底色。</summary>
        private static readonly Color HelpButtonHoverColor = Color.FromArgb(232, 242, 253);

        /// <summary>【关闭】按钮按下底色。</summary>
        private static readonly Color HelpButtonDownColor = Color.FromArgb(214, 231, 249);

        // ───────────────────── 排版尺寸（像素；内容按字体实际大小测量，窗口缩放后自动重排） ─────────────────────

        /// <summary>内容区四周留白。</summary>
        private const int ContentPadding = 20;

        /// <summary>左侧「操作」列宽（要放得下「外部程序打开」这种 7 个字的名字）。</summary>
        private const int NameColumnWidth = 150;

        /// <summary>操作列与说明列之间的间距。</summary>
        private const int ColumnGap = 18;

        /// <summary>单元格内文字离行边界的留白（上下 → 行高；左右 → 不让文字贴到行底色的边上）。</summary>
        private const int RowPadding = 6;

        /// <summary>行底色的左右外扩量（比文字区宽一点，看起来像表格的一行）。</summary>
        private const int RowEdgePadding = 8;

        /// <summary>表格行的最小高度（一行文字也留出足够空白）。</summary>
        private const int MinimumRowHeight = 30;

        /// <summary>分组标题占的高度（含标题下那条细线）。</summary>
        private const int SectionTitleHeight = 38;

        /// <summary>分组与分组之间的距离。</summary>
        private const int SectionGap = 18;

        /// <summary>底部按钮条的高度。</summary>
        private const int FooterHeight = 58;

        /// <summary>【关闭】按钮宽度。</summary>
        private const int CloseButtonWidth = 96;

        /// <summary>【关闭】按钮高度（与预览窗口工具栏按钮一致）。</summary>
        private const int CloseButtonHeight = 28;

        /// <summary>【关闭】按钮离底边 / 右边的距离。</summary>
        private const int FooterButtonMargin = 16;

        /// <summary>说明列的最小宽度（窗口被拖得很窄时也不出现负宽度）。</summary>
        private const int MinimumTextWidth = 140;

        /// <summary>滚轮一格滚动的像素（<c>MouseWheelScrollLines</c> 无效时的兜底值 = 该值）。</summary>
        private const int WheelLineHeight = 30;

        /// <summary>
        /// 单元格文字的测量格式（左对齐 / 顶对齐 / 自动换行 / 不把 &amp; 当成助记符）。
        /// 测量用「顶对齐」，绘制时再叠加竖向居中（见 <see cref="CellFlags"/>）。
        /// </summary>
        private const TextFormatFlags MeasureFlags =
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;

        /// <summary>单元格文字的绘制格式（在测量格式上加竖向居中，两列文字都对齐到行的中线）。</summary>
        private const TextFormatFlags CellFlags =
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;

        /// <summary>分组标题的绘制格式（单行、贴着细线上方）。</summary>
        private const TextFormatFlags SectionTitleFlags =
            TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

        /// <summary>顶部引导语 / 底部提示的绘制格式（整段自动换行）。</summary>
        private const TextFormatFlags NoteFlags =
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;

        /// <summary>底部提示（中文）。</summary>
        private const string NoteChinese = "本窗口只做显示，不会修改 PDF 文件。";

        /// <summary>底部提示（日本語）。</summary>
        private const string NoteJapanese = "この画面は表示専用です。PDF ファイルは変更しません。";

        /// <summary>顶部引导语（中文）：先告诉用户这张表怎么读。</summary>
        private const string IntroChinese =
            "下面分两部分：「工具栏按钮」按画面上从左到右的顺序逐个说明，「画面操作」是鼠标和键盘能做的事。";

        /// <summary>顶部引导语（日本語）。</summary>
        private const string IntroJapanese =
            "以下は 2 つの部分に分かれています。「ツールバーのボタン」は画面の左から順に各ボタンの説明、「画面の操作」はマウスとキーボードでできる操作です。";

        /// <summary>表头：左列（操作名）。</summary>
        private const string HeaderNameChinese = "操作";
        private const string HeaderNameJapanese = "操作";

        /// <summary>表头：右列（作用说明）。</summary>
        private const string HeaderDescChinese = "说明";
        private const string HeaderDescJapanese = "説明";

        private readonly Panel _pnlContent;
        private readonly VScrollBar _scrollBar;
        private readonly Panel _pnlFooter;
        private readonly Button _btnClose;

        private readonly Font _sectionFont;
        private readonly Font _nameFont;
        private readonly Font _textFont;

        /// <summary>内容已经向上滚动了多少像素（0 = 顶端）。自绘内容不用 <c>AutoScroll</c>（见 <see cref="PnlContent_Paint"/>）。</summary>
        private int _scrollOffset;

        /// <summary>按当前宽度量出来的内容总高（像素）。</summary>
        private int _contentHeight;

        /// <summary>正在重算滚动范围 / 滚动条可见性（防止布局与测量互相触发）。</summary>
        private bool _updatingMetrics;

        /// <summary>画面上要说明的全部条目（分组 → 条目，见 <see cref="CreateSections"/>）。</summary>
        private static readonly HelpSection[] Sections = CreateSections();

        /// <summary>
        /// 说明表的全部内容：<b>操作名（中文 / 日本語）+ 一句中文 + 一句日本語</b>。
        /// 操作名照抄工具栏按钮 / 快捷键的写法（中文模式写中文、日本語模式写日文），用户能直接照着自己找。
        /// </summary>
        private static HelpSection[] CreateSections()
        {
            return new HelpSection[]
            {
                new HelpSection(
                    "工具栏按钮（从左到右）", "ツールバーのボタン（左から順に）",
                    new HelpItem[]
                    {
                        new HelpItem("◀（上一页）", "◀（前のページ）",
                            "往前翻一页。已经在第 1 页时停住。键盘 ← / PageUp 同效。",
                            "前のページに戻ります。1 ページ目では止まります。キーボードの ← / PageUp でも同じです。"),
                        new HelpItem("▶（下一页）", "▶（次のページ）",
                            "往后翻一页。已经在最后一页时停住。键盘 → / PageDown 同效。",
                            "次のページに進みます。最後のページでは止まります。キーボードの → / PageDown でも同じです。"),
                        new HelpItem("页码 1 / 1", "ページ 1 / 1",
                            "左边是当前页，右边是总页数。只做显示，不能输入页码。",
                            "左が現在のページ、右が総ページ数です。表示のみで、ページ番号は入力できません。"),
                        new HelpItem("🔍−（缩小）", "🔍−（縮小）",
                            "画面缩小一档（每档 ÷1.25）。键盘 - 同效。",
                            "表示を 1 段階縮小します（1 段階 = ÷1.25）。キーボードの - でも同じです。"),
                        new HelpItem("🔍+（放大）", "🔍+（拡大）",
                            "画面放大一档（每档 ×1.25）。键盘 + 同效。",
                            "表示を 1 段階拡大します（1 段階 = ×1.25）。キーボードの + でも同じです。"),
                        new HelpItem("缩放百分比 133%", "ズーム 133%",
                            "现在的显示比例。100% = 图纸的原始大小（96 DPI 显示）。",
                            "現在の表示倍率です。100% = 図面本来の大きさ（96 DPI 表示）。"),
                        new HelpItem("↔ 适合宽度", "↔ 幅に合わせる",
                            "页面宽度正好铺满窗口，左右不用滚动。",
                            "ページの幅がウィンドウ幅にぴったり合うように表示します（左右のスクロール不要）。"),
                        new HelpItem("▣ 适合页面", "▣ ページに合わせる",
                            "整页都放进窗口（页面很大时会显示得比较小）。",
                            "ページ全体がウィンドウに収まるように表示します（大きいページは小さく表示されます）。"),
                        new HelpItem("1:1 实际大小", "1:1 実際の画面",
                            "回到 100%（1 个 PDF 点 = 1.333 像素）。",
                            "100%（1 PDF ポイント = 1.333 ピクセル）に戻します。"),
                        new HelpItem("✋ 拖动", "✋ ドラッグ",
                            "开关按钮。开启后按住左键拖动画纸（这期间不选字），按钮变蓝；再点一次恢复选字。",
                            "切り替えボタン。オンにすると左ボタンのドラッグで紙面を動かせます（この間は文字選択をしません）。オンの間はボタンが青くなり、もう一度押すと選択に戻ります。"),
                        new HelpItem("↗ 外部程序打开", "↗ PDFのアプリが開く",
                            "用电脑上关联 PDF 的程序（如 Adobe Reader）打开当前文件，方便打印、加批注。",
                            "この PDF を、パソコンで PDF に関連付けられたプログラム（Adobe Reader など）で開きます（印刷・注記用）。"),
                        new HelpItem("× 关闭", "× 閉じる",
                            "只关这个预览窗口，主窗口不受影响。",
                            "このプレビュー画面だけを閉じます（メイン画面は閉じません）。"),
                        new HelpItem("? 帮助", "? ヘルプ",
                            "打开这个说明窗口（就是现在显示的画面）。",
                            "この説明画面を開きます（いま表示している画面です）。")
                    }),
                new HelpSection(
                    "画面操作（鼠标 / 键盘）", "画面の操作（マウス / キーボード）",
                    new HelpItem[]
                    {
                        new HelpItem("Ctrl + 滚轮", "Ctrl + ホイール",
                            "放大 / 缩小。光标指着的位置保持不动。",
                            "拡大 / 縮小します。カーソルがある位置は動きません。"),
                        new HelpItem("滚轮", "ホイール",
                            "画面上下滚动。",
                            "画面を上下にスクロールします。"),
                        new HelpItem("Shift + 滚轮", "Shift + ホイール",
                            "画面左右滚动。",
                            "画面を左右にスクロールします。"),
                        new HelpItem("按住中键拖动", "中ボタンでドラッグ",
                            "临时移动画面。任何模式都能用，不必先开「✋ 拖动」。",
                            "一時的に画面を移動します。どのモードでも使えます（先に「✋ ドラッグ」をオンにする必要はありません）。"),
                        new HelpItem("左键拖拽", "左ボタンでドラッグ",
                            "选中文字（蓝底高亮）。选好后按 Ctrl+C 复制。",
                            "文字を選択します（青いハイライト）。選択後に Ctrl+C でコピーできます。"),
                        new HelpItem("双击 / 三击", "ダブル / トリプルクリック",
                            "双击选一个词，三击选一整行。",
                            "ダブルクリックで 1 単語、トリプルクリックで 1 行を選択します。"),
                        new HelpItem("Ctrl + A", "Ctrl + A",
                            "选中本页的全部文字。",
                            "このページの文字をすべて選択します。"),
                        new HelpItem("Ctrl + C", "Ctrl + C",
                            "把选中的文字复制到剪贴板。",
                            "選択した文字をクリップボードにコピーします。"),
                        new HelpItem("右键菜单", "右クリックメニュー",
                            "复制选中文字 / 全选本页文字 / 清除选择。",
                            "選択した文字をコピー / このページの文字を全選択 / 選択を解除。"),
                        new HelpItem("← → PageUp PageDown", "← → PageUp PageDown",
                            "上一页 / 下一页。",
                            "前のページ / 次のページ。"),
                        new HelpItem("+ -", "+ -",
                            "放大 / 缩小一档。",
                            "1 段階の拡大 / 縮小。"),
                        new HelpItem("Esc", "Esc",
                            "有选中的文字时先清除选择；没有选择时关闭窗口。",
                            "文字を選択中なら選択を解除し、選択がなければ画面を閉じます。"),
                        new HelpItem("拖动窗口边框", "ウィンドウの枠をドラッグ",
                            "改变窗口大小。「适合宽度」「适合页面」会自动重新算缩放（固定倍数时不变）。",
                            "ウィンドウの大きさを変えます。「幅に合わせる」「ページ全体」では自動で再計算します（固定倍率では変わりません）。")
                    })
            };
        }

        private PdfPreviewHelpForm()
        {
            Text = UiText.P("PDF 预览 - 帮助", "PDF プレビュー - ヘルプ");
            Font = new Font("微软雅黑", 9F, FontStyle.Regular, GraphicsUnit.Point, 134);
            AutoScaleMode = AutoScaleMode.None;
            BackColor = HelpBackColor;
            ClientSize = new Size(700, 680);
            MinimumSize = new Size(520, 380);
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            KeyPreview = true;

            // 字号比预览窗口大一点：这张表是给人从头读到尾的，字小了中日文都费眼
            _sectionFont = new Font(Font.FontFamily, 11F, FontStyle.Bold, GraphicsUnit.Point);
            _nameFont = new Font(Font.FontFamily, 10F, FontStyle.Bold, GraphicsUnit.Point);
            _textFont = new Font(Font.FontFamily, 9.5F, FontStyle.Regular, GraphicsUnit.Point);

            _pnlContent = new BufferedPanel();
            _pnlContent.BackColor = HelpBackColor;
            _pnlContent.Dock = DockStyle.Fill;
            // 说明表是自己画的，**不能用** AutoScroll：AutoScroll 会先把已画好的像素整体平移，
            // 再在 Paint 里按 AutoScrollPosition 偏移一次就变成「偏移两次」，
            // 滚过之后新旧两批文字叠在一起（文字互相倾轧）。改用右侧 VScrollBar + _scrollOffset。
            _pnlContent.Paint += PnlContent_Paint;
            _pnlContent.Resize += PnlContent_Resize;

            _scrollBar = new VScrollBar();
            _scrollBar.Dock = DockStyle.Right;
            _scrollBar.Visible = false;
            _scrollBar.TabStop = false;
            _scrollBar.SmallChange = WheelLineHeight;
            _scrollBar.ValueChanged += ScrollBar_ValueChanged;

            _pnlFooter = new Panel();
            _pnlFooter.BackColor = HelpFooterColor;
            _pnlFooter.Dock = DockStyle.Bottom;
            _pnlFooter.Height = FooterHeight;
            _pnlFooter.Paint += PnlFooter_Paint;
            _pnlFooter.Resize += PnlFooter_Resize;

            _btnClose = new Button();
            _btnClose.Text = UiText.P("关闭", "閉じる");
            _btnClose.Size = new Size(CloseButtonWidth, CloseButtonHeight);
            _btnClose.BackColor = Color.White;
            _btnClose.ForeColor = HelpNameColor;
            _btnClose.FlatStyle = FlatStyle.Flat;
            _btnClose.FlatAppearance.BorderColor = HelpButtonBorderColor;
            _btnClose.FlatAppearance.BorderSize = 1;
            _btnClose.FlatAppearance.MouseOverBackColor = HelpButtonHoverColor;
            _btnClose.FlatAppearance.MouseDownBackColor = HelpButtonDownColor;
            _btnClose.UseVisualStyleBackColor = false;
            _btnClose.Cursor = Cursors.Hand;
            _btnClose.DialogResult = DialogResult.Cancel;

            // 【关闭】同时是 Enter / Esc 的默认按钮：本画面只是看说明，按哪个键都退出
            AcceptButton = _btnClose;
            CancelButton = _btnClose;

            _pnlFooter.Controls.Add(_btnClose);

            // Dock 按添加顺序的逆序布局：最后添加的最先占位
            // （底部按钮条占下边 → 滚动条占右侧 → 内容区 Fill 占剩下的部分）
            Controls.Add(_pnlContent);
            Controls.Add(_scrollBar);
            Controls.Add(_pnlFooter);

            PnlFooter_Resize(null, EventArgs.Empty);
        }

        /// <summary>以模态方式显示帮助画面（<paramref name="owner"/> = 预览窗口）。</summary>
        /// <param name="owner">父窗口（预览窗口）；<c>null</c> 时居中显示在屏幕上。</param>
        public static void ShowHelp(IWin32Window owner)
        {
            using (PdfPreviewHelpForm form = new PdfPreviewHelpForm())
            {
                form.ShowDialog(owner);
            }
        }

        /// <summary>画面显示出来后才知道内容区的实际宽度：这时量一次内容总高（决定要不要滚动条）。</summary>
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            UpdateContentMetrics();
        }

        /// <summary>
        /// 滚轮：内容区是自绘的 <see cref="Panel"/>（没有子控件、也拿不到焦点），
        /// 滚轮消息不会自己落到它身上，所以在窗体这一层手动推滚动条。
        /// </summary>
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);

            if (!_scrollBar.Visible)
            {
                return;
            }

            int lines = SystemInformation.MouseWheelScrollLines;
            int step = lines > 0 ? lines * WheelLineHeight : WheelLineHeight * 3;

            SetScrollBarValue(_scrollBar.Value - e.Delta * step / 120);
        }

        /// <summary>内容区尺寸变了（窗口缩放 / 滚动条出现或消失）：重新量内容、重设滚动范围。</summary>
        private void PnlContent_Resize(object sender, EventArgs e)
        {
            UpdateContentMetrics();
        }

        /// <summary>拖滚动条 / 点上下箭头：只改绘制偏移，不重新测量。</summary>
        private void ScrollBar_ValueChanged(object sender, EventArgs e)
        {
            SetScrollOffset(_scrollBar.Value);
        }

        /// <summary>
        /// 按内容区当前的宽度重新量一遍内容总高，再决定要不要滚动条、滚动范围多大。
        /// <para>
        /// 滚动条出现 / 消失会改变内容区可用的宽度，宽度又会影响换行和总高，
        /// 所以最多量两遍（第二遍用滚动条出现后的宽度）；<see cref="_updatingMetrics"/> 挡住重入。
        /// </para>
        /// </summary>
        private void UpdateContentMetrics()
        {
            if (_updatingMetrics || _pnlContent == null || _scrollBar == null
                || _pnlContent.ClientSize.Width <= 0)
            {
                return;
            }

            _updatingMetrics = true;

            try
            {
                int viewportHeight = _pnlContent.ClientSize.Height;

                for (int pass = 0; pass < 3; pass++)
                {
                    int width = _pnlContent.ClientSize.Width;

                    if (width <= 0)
                    {
                        return;
                    }

                    _contentHeight = DrawContent(null, width, false, 0);
                    viewportHeight = _pnlContent.ClientSize.Height;

                    bool needBar = _contentHeight > viewportHeight;

                    if (_scrollBar.Visible == needBar)
                    {
                        break;
                    }

                    // 显示 / 隐藏滚动条 → 内容区宽度变化 → 再量一遍（最多两遍）
                    _scrollBar.Visible = needBar;
                }

                if (!_scrollBar.Visible)
                {
                    _scrollOffset = 0;
                }
                else
                {
                    // VScrollBar 能滚到的最下面 = Maximum - LargeChange + 1
                    _scrollBar.LargeChange = Math.Max(1, viewportHeight);
                    _scrollBar.Maximum = Math.Max(0, _contentHeight - 1);
                    SetScrollBarValue(_scrollOffset);
                }

                _pnlContent.Invalidate();
            }
            finally
            {
                _updatingMetrics = false;
            }
        }

        /// <summary>
        /// 把滚动条设到某个值（自动夹进「能滚到的范围」），随后由 <see cref="ScrollBar_ValueChanged"/> 重绘。
        /// </summary>
        /// <param name="value">希望的滚动值（像素）。</param>
        private void SetScrollBarValue(int value)
        {
            int maxValue = Math.Max(_scrollBar.Minimum, _scrollBar.Maximum - _scrollBar.LargeChange + 1);

            _scrollBar.Value = Math.Max(_scrollBar.Minimum, Math.Min(value, maxValue));
            SetScrollOffset(_scrollBar.Value);
        }

        /// <summary>设置内容向上滚动的像素数（夹进有效范围）；真的变了才重绘内容区。</summary>
        /// <param name="offset">滚动偏移（像素，0 = 顶端）。</param>
        private void SetScrollOffset(int offset)
        {
            int maxOffset = Math.Max(0, _contentHeight - _pnlContent.ClientSize.Height);

            offset = Math.Max(0, Math.Min(offset, maxOffset));

            if (offset == _scrollOffset)
            {
                return;
            }

            _scrollOffset = offset;
            _pnlContent.Invalidate();
        }

        /// <summary>
        /// 内容区自绘：先擦成白底，再整体上移 <see cref="_scrollOffset"/> 像素，把整张说明表重画一遍。
        /// 每次都是整块重画（<see cref="BufferedPanel"/> 双缓冲，不闪），所以滚过之后不会残留上一次的字。
        /// </summary>
        private void PnlContent_Paint(object sender, PaintEventArgs e)
        {
            int width = _pnlContent.ClientSize.Width;

            if (width <= 0)
            {
                return;
            }

            e.Graphics.Clear(HelpBackColor);

            // 注意：这里**不能**用 e.Graphics.TranslateTransform 来表示滚动偏移。
            // 文字是 TextRenderer（GDI 的 DrawText）画的，**GDI 文字不吃 GDI+ 的世界变换**，
            // 只有 FillRectangle / DrawLine（GDI+）会跟着平移 —— 结果就是
            // 「行底色条和分隔线滚走了、文字却留在原地」，一拖滚动条整页就错位糊成一片。
            // 所以偏移量直接加在绘制坐标上（见 DrawContent 的 scrollOffset 参数）。
            DrawContent(e.Graphics, width, true, _scrollOffset);
        }

        /// <summary>
        /// 把【关闭】按钮摆到按钮条的右下（按钮条的宽度由 <see cref="DockStyle.Bottom"/> 决定，
        /// 只有布局完成后才知道真实宽度，所以不用 <c>Anchor</c>（加入时的基准尺寸还不正确））。
        /// </summary>
        private void PnlFooter_Resize(object sender, EventArgs e)
        {
            if (_btnClose == null || _pnlFooter == null)
            {
                return;
            }

            _btnClose.Location = new Point(
                Math.Max(FooterButtonMargin, _pnlFooter.ClientSize.Width - FooterButtonMargin - _btnClose.Width),
                Math.Max(0, (_pnlFooter.ClientSize.Height - _btnClose.Height) / 2));
        }

        /// <summary>底部按钮条：上沿一条 1 像素分隔线（与预览窗口的分隔线同色）。</summary>
        private void PnlFooter_Paint(object sender, PaintEventArgs e)
        {
            int width = _pnlFooter.ClientSize.Width;

            if (width <= 0)
            {
                return;
            }

            using (Pen pen = new Pen(HelpDividerColor, 1F))
            {
                e.Graphics.DrawLine(pen, 0, 0, width, 0);
            }
        }

        /// <summary>
        /// 画（或只测量）整张说明表，返回内容总高（含上下留白）。
        /// <para>
        /// <paramref name="draw"/> = false 时只测量、不绘制（<see cref="UpdateContentMetrics"/> 用）：
        /// 测量与绘制走同一套换行规则，所以算出来的滚动范围和实际画出来的永远一致。
        /// </para>
        /// <para>
        /// 滚动偏移通过 <paramref name="scrollOffset"/> 从 <c>y</c> 的起点直接减掉，而不是给
        /// <see cref="Graphics"/> 设变换：文字走 <see cref="TextRenderer"/>（GDI），GDI 不认 GDI+ 的
        /// 世界变换，用变换会出现「底色 / 细线滚了、文字没滚」的错位（见 <see cref="PnlContent_Paint"/>）。
        /// </para>
        /// </summary>
        /// <param name="graphics">绘图面（只在 <paramref name="draw"/> = true 时使用）。</param>
        /// <param name="width">内容区客户区宽度。</param>
        /// <param name="draw">true = 边算边画；false = 只算高度。</param>
        /// <param name="scrollOffset">内容向上滚动了多少像素（测量时传 0）。</param>
        /// <returns>内容总高（像素）。</returns>
        private int DrawContent(Graphics graphics, int width, bool draw, int scrollOffset)
        {
            int left = ContentPadding;
            int right = Math.Max(left + 1, width - ContentPadding);
            int textLeft = left + NameColumnWidth + ColumnGap;
            int textWidth = Math.Max(MinimumTextWidth, right - textLeft);
            int rowLeft = left - RowEdgePadding;
            int rowWidth = Math.Max(1, right - left + RowEdgePadding * 2);

            // 起点就带滚动偏移：下面的所有 y（行、细线、底色条）都从这里累积，
            // 这样 GDI 文字和 GDI+ 图形用的是同一套坐标，滚到哪里都对齐
            int y = ContentPadding - scrollOffset;

            // 顶部引导语：先说清这张表怎么读
            string intro = UiText.P(IntroChinese, IntroJapanese);
            Size introSize = TextRenderer.MeasureText(intro, _textFont, new Size(right - left, int.MaxValue), NoteFlags);

            if (draw)
            {
                TextRenderer.DrawText(graphics, intro, _textFont,
                    new Rectangle(left, y, right - left, introSize.Height), HelpTextColor, NoteFlags);
            }

            y += introSize.Height + SectionGap;

            // 两列的表头：左列 = 操作、右列 = 说明（灰字 + 下面一条细线，弱化成「表头」）
            string headerName = UiText.P(HeaderNameChinese, HeaderNameJapanese);
            string headerDesc = UiText.P(HeaderDescChinese, HeaderDescJapanese);
            Size headerSize = TextRenderer.MeasureText(headerName, _nameFont,
                new Size(NameColumnWidth, int.MaxValue), MeasureFlags);

            if (draw)
            {
                TextRenderer.DrawText(graphics, headerName, _nameFont,
                    new Rectangle(left + RowEdgePadding, y, NameColumnWidth, headerSize.Height),
                    HelpNoteColor, MeasureFlags);
                TextRenderer.DrawText(graphics, headerDesc, _nameFont,
                    new Rectangle(textLeft, y, textWidth, headerSize.Height),
                    HelpNoteColor, MeasureFlags);

                using (Pen pen = new Pen(HelpDividerColor, 1F))
                {
                    graphics.DrawLine(pen, left, y + headerSize.Height + 2, right, y + headerSize.Height + 2);
                }
            }

            y += headerSize.Height + 8;

            for (int sectionIndex = 0; sectionIndex < Sections.Length; sectionIndex++)
            {
                HelpSection section = Sections[sectionIndex];

                if (sectionIndex > 0)
                {
                    y += SectionGap;
                }

                if (draw)
                {
                    DrawSectionTitle(graphics, section.Caption, left, right, y);
                }

                y += SectionTitleHeight;

                for (int itemIndex = 0; itemIndex < section.Items.Length; itemIndex++)
                {
                    HelpItem item = section.Items[itemIndex];
                    Size nameSize = TextRenderer.MeasureText(item.Name, _nameFont,
                        new Size(NameColumnWidth, int.MaxValue), MeasureFlags);
                    Size textSize = TextRenderer.MeasureText(item.Description, _textFont,
                        new Size(textWidth, int.MaxValue), MeasureFlags);

                    // 行高 = 两列里高的那一列 + 上下留白（只有一行文字时也留出足够空白）
                    int rowHeight = Math.Max(MinimumRowHeight,
                        Math.Max(nameSize.Height, textSize.Height) + RowPadding * 2);

                    if (draw)
                    {
                        // 隔行浅底：一行一行分得清，不会看成糊在一起的一大段
                        if (itemIndex % 2 == 1)
                        {
                            using (SolidBrush stripe = new SolidBrush(HelpRowStripeColor))
                            {
                                graphics.FillRectangle(stripe, rowLeft, y, rowWidth, rowHeight);
                            }
                        }

                        TextRenderer.DrawText(graphics, item.Name, _nameFont,
                            new Rectangle(left + RowEdgePadding, y, NameColumnWidth - RowEdgePadding, rowHeight),
                            HelpNameColor, CellFlags);
                        TextRenderer.DrawText(graphics, item.Description, _textFont,
                            new Rectangle(textLeft, y, textWidth, rowHeight), HelpTextColor, CellFlags);
                    }

                    y += rowHeight;
                }
            }

            // 表格下面再加一句「本窗口只做显示」
            y += SectionGap;

            string note = UiText.P(NoteChinese, NoteJapanese);
            Size noteSize = TextRenderer.MeasureText(note, _textFont,
                new Size(right - left, int.MaxValue), NoteFlags);

            if (draw)
            {
                TextRenderer.DrawText(graphics, note, _textFont,
                    new Rectangle(left, y, right - left, noteSize.Height), HelpNoteColor, NoteFlags);
            }

            // y 里已经减掉了 scrollOffset，加回来才是「与滚动位置无关」的内容总高
            return y + noteSize.Height + ContentPadding + scrollOffset;
        }

        /// <summary>分组标题：强调蓝粗体 + 下面一条整行的浅色细线（两组的界限一眼就分得出）。</summary>
        /// <param name="graphics">绘图面。</param>
        /// <param name="caption">标题文字（已按当前语言取好）。</param>
        /// <param name="left">内容左边界。</param>
        /// <param name="right">内容右边界。</param>
        /// <param name="top">标题区上边界。</param>
        private void DrawSectionTitle(Graphics graphics, string caption, int left, int right, int top)
        {
            int titleHeight = SectionTitleHeight - 10;

            TextRenderer.DrawText(graphics, caption, _sectionFont,
                new Rectangle(left, top, right - left, titleHeight), HelpSectionColor, SectionTitleFlags);

            // 标题下沿画整行细线：标题和下面的条目之间有条界限，条目再多也不会读串行
            int lineY = top + titleHeight + 3;

            using (Pen pen = new Pen(HelpDividerColor, 1F))
            {
                graphics.DrawLine(pen, left, lineY, right, lineY);
            }
        }

        /// <summary>释放自绘用的三个字体（窗体自己的 <see cref="Control.Font"/> 由基类释放）。</summary>
        /// <param name="disposing">true = 同时释放托管资源。</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_sectionFont != null)
                {
                    _sectionFont.Dispose();
                }

                if (_nameFont != null)
                {
                    _nameFont.Dispose();
                }

                if (_textFont != null)
                {
                    _textFont.Dispose();
                }
            }

            base.Dispose(disposing);
        }

        /// <summary>
        /// 开了双缓冲的 <see cref="Panel"/>：内容是整块自绘的、滚动时整屏重画，
        /// 不开双缓冲会看到闪（<see cref="Panel"/> 默认不双缓冲）。
        /// </summary>
        private sealed class BufferedPanel : Panel
        {
            public BufferedPanel()
            {
                SetStyle(
                    ControlStyles.OptimizedDoubleBuffer
                    | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.UserPaint
                    | ControlStyles.ResizeRedraw,
                    true);
                UpdateStyles();
            }
        }

        /// <summary>说明表里的一行：操作名（中 / 日）+ 一句中文 + 一句日本語（都用 <see cref="UiText.P"/> 按当前语言取值）。</summary>
        private sealed class HelpItem
        {
            private readonly string _nameChinese;
            private readonly string _nameJapanese;
            private readonly string _chinese;
            private readonly string _japanese;

            public HelpItem(string nameChinese, string nameJapanese, string chinese, string japanese)
            {
                _nameChinese = nameChinese ?? string.Empty;
                _nameJapanese = nameJapanese ?? string.Empty;
                _chinese = chinese ?? string.Empty;
                _japanese = japanese ?? string.Empty;
            }

            /// <summary>
            /// 操作名：照抄画面上按钮 / 快捷键的写法，但**跟着界面语言变** ——
            /// 日本語模式下工具栏按钮显示「↔ 幅に合わせる」，这里也写「↔ 幅に合わせる」，
            /// 用户才能照着一行一行对上画面（以前只有中文，日文模式下第一列全是中文）。
            /// </summary>
            public string Name
            {
                get { return UiText.P(_nameChinese, _nameJapanese); }
            }

            /// <summary>作用说明（按当前界面语言返回中文或日本語）。</summary>
            public string Description
            {
                get { return UiText.P(_chinese, _japanese); }
            }
        }

        /// <summary>说明表的一组：分组标题 + 组内的行。</summary>
        private sealed class HelpSection
        {
            private readonly string _captionChinese;
            private readonly string _captionJapanese;

            public HelpSection(string captionChinese, string captionJapanese, HelpItem[] items)
            {
                _captionChinese = captionChinese ?? string.Empty;
                _captionJapanese = captionJapanese ?? string.Empty;
                Items = items ?? new HelpItem[0];
            }

            /// <summary>分组标题（按当前界面语言返回中文或日本語）。</summary>
            public string Caption
            {
                get { return UiText.P(_captionChinese, _captionJapanese); }
            }

            /// <summary>这一组里的行。</summary>
            public HelpItem[] Items { get; private set; }
        }
    }
}
