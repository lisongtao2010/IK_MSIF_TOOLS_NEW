using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace MSIFAITOOLS
{
    /// <summary>
    /// 主画面【分类结果】标签页底部工具条（<c>pnlClassifyBar</c>）的自适应布局。
    /// <para>
    /// 这一条上有三种东西：左边是「共 N 个文件…」的摘要文字（<c>lblClassifySummary</c>）、
    /// 中间是「选中即预览」勾选框（<c>chkAutoPreview</c>）、右边是
    /// 【部品信息】/【预览（PDF / Excel）】/【打开分类目录】三个按钮。
    /// </para>
    /// <para>
    /// <b>为什么需要这里</b>：设计器里三个按钮是 <c>Anchor = Top,Right</c>，窗口一变窄就整排往左滑，
    /// 而摘要文字 / 勾选框是固定左对齐的 —— 窗口拉到最小时按钮会压在文字和勾选框上
    /// （日本語的按钮文字更长，滑得更早）。这里改成<b>由代码统一计算位置</b>：
    /// </para>
    /// <list type="bullet">
    /// <item>按钮宽度 = <c>max(设计宽度, 量出来的文字宽 + 16)</c>：中文模式取设计宽度（外观与设计器完全一致），
    /// 日本語模式按文字量变宽，不会把字裁掉；</item>
    /// <item><b>勾选框和三个按钮是一组，一起贴右边</b>：勾选框紧贴在按钮组左边、跟着右边界走
    /// （以前勾选框固定跟在摘要文字后面，窗口一变宽就落在中间，和按钮之间空出一大片）；</item>
    /// <item><b>摘要文字占满勾选框左边的全部空间</b>：窗口越宽文字区域越大（统计文字能完整显示），
    /// 只有窄到放不下时才由 <c>AutoEllipsis</c> 压成「…」（压到 <see cref="ClassifyBarMinLabelWidth"/> 为止）；</item>
    /// <item>再窄就自动换行：摘要文字留在第 1 行、勾选框贴右边，三个按钮整体换到第 2 行贴右边，
    /// <c>pnlClassifyBar.Height = 行数 × 44</c>，上面的表格自动让出高度 —— <b>任何宽度下都不会互相遮挡</b>。</item>
    /// </list>
    /// <para>
    /// 布局基准（设计器坐标）在 <see cref="InitializeClassifyBarLayout"/> 里从控件自身读取，
    /// 不写死数字：<c>AutoScaleMode.Font</c> 在非 100% DPI 下会把设计坐标整体放大，
    /// 读取运行时的真实值才能和 <c>pnlClassifyBar</c> 的实际宽度对上。
    /// 所以这个方法在 <c>Form1_Shown</c>（自动缩放之后）里调用，而不是构造函数里。
    /// </para>
    /// </summary>
    public partial class Form1
    {
        /// <summary>变窄后右端按钮的右边留白（设计器里是 130，窗口变窄时逐步收到这个值）。</summary>
        private const int ClassifyBarCompactRightMargin = 8;

        /// <summary>摘要文字能压缩到的最小宽度（再窄就换行，避免文字被压成只剩省略号）。</summary>
        private const int ClassifyBarMinLabelWidth = 120;

        /// <summary>按钮之间的间距（设计器里是 6）。</summary>
        private const int ClassifyBarButtonGap = 6;

        /// <summary>同一行里相邻控件的间距（设计器里摘要文字 → 勾选框是 6）。</summary>
        private const int ClassifyBarItemGap = 6;

        /// <summary>按钮宽度 = 文字宽 + 这个值（与 <c>PdfPreviewForm</c> 工具栏的口径一致）。</summary>
        private const int ClassifyBarTextPadding = 16;

        /// <summary>勾选框宽度 = 文字宽 + 这个值（勾选框本身的口字形也要占地方）。</summary>
        private const int ClassifyBarCheckPadding = 20;

        /// <summary>布局基准是否已经记录好（<c>Form1_Shown</c> 里记录，之前不排版）。</summary>
        private bool _classifyBarLayoutReady;

        /// <summary>正在排版（防止设置 Height 触发的 SizeChanged 递归重入）。</summary>
        private bool _classifyBarLayoutBusy;

        /// <summary>设计基准：<c>pnlClassifyBar</c> 的宽度（运行时按 DPI 缩放后的值）。</summary>
        private int _classifyBarDesignWidth;

        /// <summary>设计基准：<c>pnlClassifyBar</c> 的高度 = 一行的高度（设计器 44）。</summary>
        private int _classifyBarDesignHeight;

        /// <summary>设计基准：最后一个按钮右边界到面板右边界的距离（设计器 130）。</summary>
        private int _classifyBarDesignRightMargin;

        /// <summary>设计基准：摘要文字的左 / 上 / 宽。</summary>
        private int _classifyBarDesignLabelLeft;

        /// <summary>设计基准：摘要文字的上边。</summary>
        private int _classifyBarDesignLabelTop;

        /// <summary>
        /// 设计基准：摘要文字的设计宽度（单行模式下文字占满左侧剩余空间，此值只当多行模式的宽度上限参考）。
        /// </summary>
        private int _classifyBarDesignLabelWidth;

        /// <summary>设计基准：勾选框的上边。</summary>
        private int _classifyBarDesignCheckTop;

        /// <summary>设计基准：勾选框的宽度（文字变长时按文字量放大，这里只当最小值）。</summary>
        private int _classifyBarDesignCheckWidth;

        /// <summary>设计基准：摘要文字右边界 → 勾选框左边界（设计器 6）。</summary>
        private int _classifyBarDesignGapLabelToCheck;

        /// <summary>设计基准：勾选框右边界 → 第一个按钮左边界（设计器 15）。</summary>
        private int _classifyBarDesignGapToButtons;

        /// <summary>设计基准：按钮的上边（设计器 8）。</summary>
        private int _classifyBarDesignButtonTop;

        /// <summary>右端按钮，顺序与设计器一致（从左到右）。</summary>
        private readonly List<Button> _classifyBarButtons = new List<Button>();

        /// <summary>右端按钮的设计宽度（宽度随文字量变化时用它做下限）。</summary>
        private int[] _classifyBarButtonDesignWidths = new int[0];

        /// <summary>
        /// 记录布局基准并做第一次排版。
        /// <para>
        /// 必须在窗体的自动缩放（DPI / 字体）完成之后调用（见 <c>Form1_Shown</c>），
        /// 否则记录到的是设计器的原始坐标，与运行时的实际宽度对不上。
        /// </para>
        /// </summary>
        private void InitializeClassifyBarLayout()
        {
            if (_classifyBarLayoutReady ||
                pnlClassifyBar == null ||
                lblClassifySummary == null ||
                chkAutoPreview == null ||
                btnPartInfo == null ||
                btnPreviewPdf == null ||
                btnOpenClassifyDir == null)
            {
                return;
            }

            if (pnlClassifyBar.Width <= 0 || pnlClassifyBar.Height <= 0)
            {
                return;
            }

            _classifyBarButtons.Clear();
            _classifyBarButtons.Add(btnPartInfo);
            _classifyBarButtons.Add(btnPreviewPdf);
            _classifyBarButtons.Add(btnOpenClassifyDir);

            _classifyBarButtonDesignWidths = new int[_classifyBarButtons.Count];

            for (int i = 0; i < _classifyBarButtons.Count; i++)
            {
                _classifyBarButtonDesignWidths[i] = _classifyBarButtons[i].Width;
            }

            _classifyBarDesignWidth = pnlClassifyBar.Width;
            _classifyBarDesignHeight = pnlClassifyBar.Height;
            _classifyBarDesignLabelLeft = lblClassifySummary.Left;
            _classifyBarDesignLabelTop = lblClassifySummary.Top;
            _classifyBarDesignLabelWidth = lblClassifySummary.Width;
            _classifyBarDesignCheckTop = chkAutoPreview.Top;
            _classifyBarDesignCheckWidth = chkAutoPreview.Width;
            _classifyBarDesignButtonTop = btnPartInfo.Top;
            _classifyBarDesignGapLabelToCheck = Math.Max(ClassifyBarItemGap,
                chkAutoPreview.Left - lblClassifySummary.Right);
            _classifyBarDesignGapToButtons = Math.Max(ClassifyBarItemGap,
                btnPartInfo.Left - chkAutoPreview.Right);
            _classifyBarDesignRightMargin = Math.Max(ClassifyBarCompactRightMargin,
                _classifyBarDesignWidth - btnOpenClassifyDir.Right);

            // 位置改由 LayoutClassifyBar 统一计算 → 取消按钮的右端锚定，
            // 免得「锚定」和「排版」两套逻辑互相拉扯（Anchor 改成 Top,Left 不会立刻移动控件）
            foreach (Button button in _classifyBarButtons)
            {
                button.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            }

            // 勾选框改成固定宽度：AutoSize 会在设完 Width 之后又按文字改回去，
            // 宽度改由 MeasureClassifyBarText 按当前文字算（切换语言时跟着变）
            chkAutoPreview.AutoSize = false;
            chkAutoPreview.Width = _classifyBarDesignCheckWidth;

            _classifyBarLayoutReady = true;

            // 摘要文字 / 勾选框的文字变了（统计刷新、切语言）也重排一次：
            // 勾选框的宽度是按文字量算的，文字变长必须跟着变宽，否则会压到右边的按钮上
            lblClassifySummary.TextChanged += ClassifyBar_SizeChanged;
            chkAutoPreview.TextChanged += ClassifyBar_SizeChanged;

            LayoutClassifyBar();
        }

        /// <summary><c>pnlClassifyBar</c> 尺寸变化（拉窗口 / 切【分类结果】全画面）时重新排版。</summary>
        private void ClassifyBar_SizeChanged(object sender, EventArgs e)
        {
            LayoutClassifyBar();
        }

        /// <summary>按当前宽度 / 文字量重新摆放【分类结果】底部工具条（可重复调用）。</summary>
        private void LayoutClassifyBar()
        {
            if (!_classifyBarLayoutReady || _classifyBarLayoutBusy)
            {
                return;
            }

            if (IsDisposed || Disposing || pnlClassifyBar == null || pnlClassifyBar.IsDisposed)
            {
                return;
            }

            _classifyBarLayoutBusy = true;

            try
            {
                LayoutClassifyBarCore();
            }
            finally
            {
                _classifyBarLayoutBusy = false;
            }
        }

        /// <summary>
        /// 排版实体：先按「一行」试排，放不下就换行。
        /// 所有坐标都相对 <c>pnlClassifyBar</c>，与设计器同一套基准。
        /// </summary>
        private void LayoutClassifyBarCore()
        {
            int width = pnlClassifyBar.ClientSize.Width;

            if (width <= 0)
            {
                return;
            }

            // 右端留白：宽到设计宽度以上时 = 设计器的 130（与原来的 Anchor 行为一致，
            // 窗口变宽时按钮跟着右移）；比设计宽度窄以后逐渐收到 8，把地方让给文字
            int margin = Math.Max(ClassifyBarCompactRightMargin,
                _classifyBarDesignRightMargin - Math.Max(0, _classifyBarDesignWidth - width));

            // 右端按钮：宽度按当前文字量算（日本語更长），一行放不下就整体换到下一行
            int buttonCount = _classifyBarButtons.Count;
            int[] buttonWidths = new int[buttonCount];
            int buttonTotal = 0;

            for (int i = 0; i < buttonCount; i++)
            {
                Button button = _classifyBarButtons[i];
                int designWidth = i < _classifyBarButtonDesignWidths.Length
                    ? _classifyBarButtonDesignWidths[i]
                    : button.Width;

                buttonWidths[i] = Math.Max(designWidth, MeasureClassifyBarText(button, ClassifyBarTextPadding));
                buttonTotal += buttonWidths[i];

                if (i > 0)
                {
                    buttonTotal += ClassifyBarButtonGap;
                }
            }

            int checkWidth = Math.Max(_classifyBarDesignCheckWidth,
                MeasureClassifyBarText(chkAutoPreview, ClassifyBarCheckPadding));

            // 右端组的左边界：三个按钮贴右边，勾选框紧贴在按钮组左边
            // （勾选框跟着右边界走 —— 以前它固定跟在摘要文字后面，窗口一变宽就落在中间、
            // 和右边的按钮之间空出一大片，看起来没对齐）
            int buttonGroupLeft = width - margin - buttonTotal;
            int checkLeft = buttonGroupLeft - _classifyBarDesignGapToButtons - checkWidth;

            // 摘要文字占满勾选框左边的全部空间：窗口越宽文字区域越大（「共 N 个文件…」能完整显示），
            // 只有窄到放不下时才由 AutoEllipsis 压成「…」；压到 ClassifyBarMinLabelWidth 以下就换行
            int labelWidth = checkLeft - _classifyBarDesignGapLabelToCheck
                             - _classifyBarDesignLabelLeft;

            if (labelWidth >= ClassifyBarMinLabelWidth)
            {
                LayoutClassifyBarSingleRow(labelWidth, checkLeft, checkWidth, buttonWidths, buttonGroupLeft);
                return;
            }

            LayoutClassifyBarMultiRow(width, checkWidth, buttonWidths);
        }

        /// <summary>
        /// 一行排得下：摘要文字（左对齐、占满左侧剩余宽度）→ 勾选框 + 右端按钮（两者一起贴右边）。
        /// 宽到设计宽度（840）时坐标与设计器完全一致（摘要文字 6 / 416、勾选框 428、按钮 530 / 626 / 722）。
        /// </summary>
        private void LayoutClassifyBarSingleRow(int labelWidth, int checkLeft, int checkWidth,
            int[] buttonWidths, int buttonGroupLeft)
        {
            SetClassifyBarBounds(lblClassifySummary,
                _classifyBarDesignLabelLeft, _classifyBarDesignLabelTop,
                labelWidth, lblClassifySummary.Height);

            SetClassifyBarBounds(chkAutoPreview,
                checkLeft, _classifyBarDesignCheckTop,
                checkWidth, chkAutoPreview.Height);

            int x = buttonGroupLeft;

            for (int i = 0; i < _classifyBarButtons.Count; i++)
            {
                Button button = _classifyBarButtons[i];

                SetClassifyBarBounds(button,
                    x, _classifyBarDesignButtonTop,
                    buttonWidths[i], button.Height);

                x += buttonWidths[i] + ClassifyBarButtonGap;
            }

            SetClassifyBarHeight(_classifyBarDesignHeight);
        }

        /// <summary>
        /// 一行放不下：摘要文字 + 勾选框留在第 1 行（勾选框贴右边），
        /// 右端按钮整体换到下面的行（每行贴右边，一行放不下几个就继续往下换）。
        /// 工具条高度 = 行数 × 设计高度，上面的表格自动让出高度。
        /// </summary>
        private void LayoutClassifyBarMultiRow(int width, int checkWidth, int[] buttonWidths)
        {
            int rowHeight = _classifyBarDesignHeight;
            int labelTop = Math.Max(0, (rowHeight - lblClassifySummary.Height) / 2);
            int checkTop = Math.Max(0, (rowHeight - chkAutoPreview.Height) / 2);

            // 第 1 行放「摘要文字 + 勾选框」还够不够宽？（勾选框贴右边）
            int firstRowLabelWidth = width - _classifyBarDesignLabelLeft
                                     - ClassifyBarItemGap - checkWidth
                                     - ClassifyBarCompactRightMargin;

            int row;

            if (firstRowLabelWidth >= ClassifyBarMinLabelWidth)
            {
                SetClassifyBarBounds(lblClassifySummary,
                    _classifyBarDesignLabelLeft, labelTop,
                    Math.Min(_classifyBarDesignLabelWidth, firstRowLabelWidth), lblClassifySummary.Height);

                SetClassifyBarBounds(chkAutoPreview,
                    width - ClassifyBarCompactRightMargin - checkWidth, checkTop,
                    checkWidth, chkAutoPreview.Height);

                row = 1;
            }
            else
            {
                // 窄到连「摘要文字 + 勾选框」都放不下：摘要文字占满第 1 行，勾选框单独一行
                // （勾选框仍然贴右边，与下面按钮组同一侧对齐）
                SetClassifyBarBounds(lblClassifySummary,
                    _classifyBarDesignLabelLeft, labelTop,
                    Math.Max(ClassifyBarMinLabelWidth / 2,
                        width - _classifyBarDesignLabelLeft - ClassifyBarCompactRightMargin),
                    lblClassifySummary.Height);

                SetClassifyBarBounds(chkAutoPreview,
                    Math.Max(ClassifyBarCompactRightMargin,
                        width - ClassifyBarCompactRightMargin - checkWidth),
                    rowHeight + checkTop,
                    checkWidth, chkAutoPreview.Height);

                row = 2;
            }

            // 右端按钮：从第 row 行开始摊（每行贴右边；宽度不够就继续往下换行）
            int available = Math.Max(1, width - ClassifyBarCompactRightMargin * 2);
            int index = 0;

            while (index < buttonWidths.Length)
            {
                int take = 0;
                int used = 0;

                for (int i = index; i < buttonWidths.Length; i++)
                {
                    int add = buttonWidths[i] + (take == 0 ? 0 : ClassifyBarButtonGap);

                    if (take > 0 && used + add > available)
                    {
                        break;
                    }

                    used += add;
                    take++;
                }

                if (take == 0)
                {
                    // 单个按钮比整条还宽（极端情况）：仍然放一个，至少不会消失
                    take = 1;
                    used = buttonWidths[index];
                }

                int rowTop = row * rowHeight;
                int x = width - ClassifyBarCompactRightMargin - used;

                if (x < ClassifyBarCompactRightMargin)
                {
                    x = ClassifyBarCompactRightMargin;
                }

                for (int i = 0; i < take; i++)
                {
                    Button button = _classifyBarButtons[index + i];

                    SetClassifyBarBounds(button,
                        x, rowTop + Math.Max(0, (rowHeight - button.Height) / 2),
                        buttonWidths[index + i], button.Height);

                    x += buttonWidths[index + i] + ClassifyBarButtonGap;
                }

                index += take;
                row++;
            }

            SetClassifyBarHeight(row * rowHeight);
        }

        /// <summary>工具条高度（行数 × 设计高度）：只有真的变了才赋值，避免多余的布局。</summary>
        private void SetClassifyBarHeight(int height)
        {
            if (height <= 0 || pnlClassifyBar.Height == height)
            {
                return;
            }

            pnlClassifyBar.Height = height;
        }

        /// <summary>设置控件位置 / 尺寸：与当前值相同就跳过（减少闪烁）。</summary>
        private static void SetClassifyBarBounds(Control control, int x, int y, int width, int height)
        {
            if (control == null)
            {
                return;
            }

            if (width < 0)
            {
                width = 0;
            }

            if (height < 0)
            {
                height = 0;
            }

            if (control.Left == x && control.Top == y && control.Width == width && control.Height == height)
            {
                return;
            }

            control.SetBounds(x, y, width, height);
        }

        /// <summary>
        /// 按控件当前字体量出文字宽度（中文短、日本語长，用来决定按钮 / 勾选框要不要变宽）。
        /// 注意：不能用控件当前的 Width，否则切回中文时宽度会「只会变大不会变小」。
        /// </summary>
        private static int MeasureClassifyBarText(Control control, int padding)
        {
            if (control == null)
            {
                return 0;
            }

            string text = control.Text ?? string.Empty;

            if (text.Length == 0)
            {
                return padding;
            }

            Size size = TextRenderer.MeasureText(text, control.Font);

            return size.Width + padding;
        }
    }
}
