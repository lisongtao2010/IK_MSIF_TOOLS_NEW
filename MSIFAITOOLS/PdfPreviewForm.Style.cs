using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using MSIFAITOOLS.Services;

namespace MSIFAITOOLS
{
    /// <summary>
    /// PdfPreviewForm 的外观（浅色扁平主题）：按钮 / 数值标签的配色、工具栏与画布的分隔线、
    /// 页面纸面的柔和阴影与细边框、未加载 PDF 时的空白页提示。
    /// <para>
    /// 只负责「配色」和「画」，不改排版与业务逻辑：工具栏按文字量重排见
    /// <c>InitializeToolbarLayout</c> / <c>LayoutToolbar</c>，页面渲染与缩放见 <c>RenderPage</c> / <c>LayoutPage</c>。
    /// </para>
    /// <para>
    /// 窗口 / 工具栏 / 画布 / 状态栏的<b>底色</b>留在设计器里（<c>PdfPreviewForm.Designer.cs</c>），
    /// 与本案是同一套色：工具栏 #F7F9FC、画布 #ECEFF4、状态栏 #FAFBFD。
    /// </para>
    /// </summary>
    public partial class PdfPreviewForm
    {
        // ───────────────────────── 配色（浅色 + 单一强调蓝） ─────────────────────────

        /// <summary>按钮底色（白色压在浅色工具栏上，层次比原来的浅灰蓝实心底清爽）。</summary>
        private static readonly Color PreviewButtonBackColor = Color.FromArgb(255, 255, 255);

        /// <summary>按钮边框（浅灰蓝，1 像素）。</summary>
        private static readonly Color PreviewButtonBorderColor = Color.FromArgb(208, 217, 228);

        /// <summary>按钮悬停时的底色（淡蓝）。</summary>
        private static readonly Color PreviewButtonHoverColor = Color.FromArgb(232, 242, 253);

        /// <summary>按钮按下时的底色。</summary>
        private static readonly Color PreviewButtonDownColor = Color.FromArgb(214, 231, 249);

        /// <summary>按钮文字色（深蓝灰，比纯黑柔和）。</summary>
        private static readonly Color PreviewButtonTextColor = Color.FromArgb(45, 62, 80);

        /// <summary>开关按钮（✋ 拖动）开启时的底色。</summary>
        private static readonly Color PreviewToggleBackColor = Color.FromArgb(219, 235, 253);

        /// <summary>开关按钮开启时的文字色。</summary>
        private static readonly Color PreviewToggleTextColor = Color.FromArgb(9, 82, 156);

        /// <summary>开关按钮开启时的边框色（与选字高亮、缩放等的强调蓝一致）。</summary>
        private static readonly Color PreviewToggleBorderColor = Color.FromArgb(0, 120, 215);

        /// <summary>页码 / 缩放百分比这类「数值牌」的底色。</summary>
        private static readonly Color PreviewValueBackColor = Color.FromArgb(234, 240, 247);

        /// <summary>数值牌的文字色。</summary>
        private static readonly Color PreviewValueTextColor = Color.FromArgb(43, 74, 99);

        /// <summary>分隔线（工具栏下沿 / 画布下沿即状态栏上沿）。</summary>
        private static readonly Color PreviewDividerColor = Color.FromArgb(213, 221, 231);

        /// <summary>工具栏内部把按钮按功能分组的浅色竖线。</summary>
        private static readonly Color PreviewGroupLineColor = Color.FromArgb(226, 232, 240);

        /// <summary>页面纸面的 1 像素边框（原先 <c>BorderStyle.FixedSingle</c> 是系统深灰，换成浅灰）。</summary>
        private static readonly Color PreviewPageBorderColor = Color.FromArgb(203, 212, 223);

        /// <summary>页面纸面的阴影色（每层透明度很低，叠起来是柔和投影）。</summary>
        private static readonly Color PreviewPageShadowColor = Color.FromArgb(90, 104, 122);

        /// <summary>「尚未选择 PDF」占位提示的标题色。</summary>
        private static readonly Color PreviewEmptyHintColor = Color.FromArgb(160, 171, 185);

        /// <summary>「尚未选择 PDF」占位提示的副标题色（更淡）。</summary>
        private static readonly Color PreviewEmptyHintSubColor = Color.FromArgb(190, 199, 210);

        /// <summary>状态栏的正常文字色。</summary>
        private static readonly Color PreviewStatusTextColor = Color.FromArgb(58, 78, 96);

        /// <summary>状态栏的错误文字色（<c>ShowError</c> 用）。</summary>
        private static readonly Color PreviewStatusErrorColor = Color.FromArgb(198, 40, 40);

        /// <summary>页面阴影从内到外每层的透明度（内层最深，越往外越淡）。</summary>
        private static readonly int[] PreviewPageShadowAlphas = { 16, 12, 8, 5 };

        /// <summary>页面阴影的层数（每层向外扩 1 像素）。</summary>
        private const int PreviewPageShadowLayers = 4;

        /// <summary>最近一次画在画布上的「页面 + 阴影」区域（页面移动时用来擦掉旧阴影）。</summary>
        private Rectangle _paintedPageBounds;

        /// <summary>
        /// 统一工具栏按钮外观：白底 + 1 像素浅灰蓝边框 + 悬停 / 按下的淡蓝反馈 + 手形光标
        /// （原来的浅灰蓝实心底在浅色工具栏上发闷，白底更清爽；构造里由 <see cref="ApplyButtonStyle"/> 调用）。
        /// </summary>
        private void ApplyPreviewButtonStyle()
        {
            foreach (Control control in pnlToolbar.Controls)
            {
                Button button = control as Button;

                if (button == null)
                {
                    continue;
                }

                button.BackColor = PreviewButtonBackColor;
                button.ForeColor = PreviewButtonTextColor;
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = PreviewButtonBorderColor;
                button.FlatAppearance.BorderSize = 1;
                button.FlatAppearance.MouseOverBackColor = PreviewButtonHoverColor;
                button.FlatAppearance.MouseDownBackColor = PreviewButtonDownColor;
                button.Cursor = Cursors.Hand;
                button.UseVisualStyleBackColor = false;
            }
        }

        /// <summary>
        /// 「✋ 拖动」开关按钮两种状态的外观：开启 = 淡蓝底 + 蓝字 + 蓝框；关闭 = 与其它按钮完全一样。
        /// </summary>
        /// <param name="enabled">当前是否处于拖动模式。</param>
        private void ApplyPanButtonStyle(bool enabled)
        {
            if (btnPan == null)
            {
                return;
            }

            btnPan.BackColor = enabled ? PreviewToggleBackColor : PreviewButtonBackColor;
            btnPan.ForeColor = enabled ? PreviewToggleTextColor : PreviewButtonTextColor;
            btnPan.FlatAppearance.BorderColor = enabled ? PreviewToggleBorderColor : PreviewButtonBorderColor;
        }

        /// <summary>
        /// 挂上外观相关的事件（构造末尾调用一次）：
        /// 工具栏下沿分隔线与分组竖线、画布上的纸面阴影 / 细边框、空白页提示、数值牌配色。
        /// </summary>
        private void InitializePreviewTheme()
        {
            // 状态栏文字色（出错时由 ShowError 改成红色）
            lblStatus.ForeColor = PreviewStatusTextColor;

            // 帮助按钮是 28×28 的方形小按钮：文字「?」稍加大加粗才看得清
            // （宽度仍取设计器下限 28，见 LayoutToolbarCore 的 GetToolbarControlWidth）
            if (btnHelp != null)
            {
                btnHelp.Font = new Font(btnHelp.Font.FontFamily, 10.5F, FontStyle.Bold, GraphicsUnit.Point);
            }

            // 只有符号的按钮（◀ / ▶ / 🔍− / 🔍+）：按钮只有 34 / 44 像素宽，字号放大一点符号才醒目
            // （翻页箭头加粗；宽度下限见 PdfPreviewForm.cs 的 ToolbarLeftBaseWidths）
            ApplySymbolButtonFont(btnPrev, 10.5F, FontStyle.Bold);
            ApplySymbolButtonFont(btnNext, 10.5F, FontStyle.Bold);
            ApplySymbolButtonFont(btnZoomOut, 10.5F, FontStyle.Regular);
            ApplySymbolButtonFont(btnZoomIn, 10.5F, FontStyle.Regular);

            // 页码 / 缩放百分比的「数值牌」：浅底细字，和按钮区分开
            lblPageInfo.BackColor = PreviewValueBackColor;
            lblPageInfo.ForeColor = PreviewValueTextColor;
            lblZoom.BackColor = PreviewValueBackColor;
            lblZoom.ForeColor = PreviewValueTextColor;

            // 工具栏：下沿分隔线 + 把按钮按功能分组的浅色竖线
            pnlToolbar.Paint += PnlToolbar_Paint;

            // 画布：纸面阴影 / 细边框 / 下沿分隔线（状态栏上沿）
            pnlCanvas.Paint += PnlCanvas_Paint;

            // 纸面在画布里的位置或大小变了（换页、缩放、居中、滚动）→ 擦掉旧阴影、画新阴影
            picPage.LocationChanged += PicPage_BoundsChanged;
            picPage.SizeChanged += PicPage_BoundsChanged;

            // 还没打开 PDF 时，在空白纸面上写一句提示（浅灰、居中）
            picPage.Paint += PicPage_PaintEmptyHint;

            // 上面把「只有符号」的按钮字号调大了：按新字号重排一次工具栏
            // （宽度 = max(设计宽度, 文字宽 + 留白)，见 LayoutToolbarCore / GetToolbarControlWidth）
            LayoutToolbar();
        }

        /// <summary>
        /// 把「只有符号」的按钮字号调大：按钮只有 34 / 44 像素宽，符号按默认 9pt 太小。
        /// （符号本身的宽度也会变，排版会按新字体重新测量，见 <see cref="GetToolbarControlWidth"/>）
        /// </summary>
        /// <param name="button">工具栏上的符号按钮（<c>null</c> 时什么也不做）。</param>
        /// <param name="size">字号（pt）。</param>
        /// <param name="style">粗细（翻页箭头用粗体，放大镜用常规）。</param>
        private static void ApplySymbolButtonFont(Button button, float size, FontStyle style)
        {
            if (button == null)
            {
                return;
            }

            button.Font = new Font(button.Font.FontFamily, size, style, GraphicsUnit.Point);
        }

        /// <summary>工具栏：下沿分隔线 + 三根把按钮按功能分组的浅色竖线。</summary>
        private void PnlToolbar_Paint(object sender, PaintEventArgs e)
        {
            int width = pnlToolbar.ClientSize.Width;
            int height = pnlToolbar.ClientSize.Height;

            if (width <= 0 || height <= 0)
            {
                return;
            }

            // 下沿：和画布之间一条 1 像素细线（工具栏本身不带边框）
            using (Pen pen = new Pen(PreviewDividerColor, 1F))
            {
                e.Graphics.DrawLine(pen, 0, height - 1, width, height - 1);
            }

            if (_toolbarLeftControls == null || _toolbarLeftControls.Length < 10)
            {
                return;
            }

            // 分组：[◀ ▶ 页码] | [🔍− 🔍+ 百分比] | [↔ 适合宽度 ▣ 适合页面 1:1 实际大小] | [✋ 拖动]
            DrawToolbarGroupLine(e.Graphics, 3);
            DrawToolbarGroupLine(e.Graphics, 6);
            DrawToolbarGroupLine(e.Graphics, 9);
        }

        /// <summary>
        /// 在工具栏第 <paramref name="index"/> 个控件前面画一根分组竖线。
        /// 它和前一个控件不在同一行时（窗口变窄、日语文字变长导致换行）不画，免得竖线横穿到别处。
        /// </summary>
        /// <param name="graphics">工具栏的绘图面。</param>
        /// <param name="index">分组线右侧控件的下标（见 <see cref="InitializeToolbarLayout"/> 里的表）。</param>
        private void DrawToolbarGroupLine(Graphics graphics, int index)
        {
            if (_toolbarLeftControls == null || index <= 0 || index >= _toolbarLeftControls.Length)
            {
                return;
            }

            Control right = _toolbarLeftControls[index];
            Control left = _toolbarLeftControls[index - 1];

            if (right == null || left == null)
            {
                return;
            }

            // 同一行才画：按钮是 Y=9 / 高 28，页码 / 百分比标签是 Y=15 / 高 17，
            // 所以不能比较 Top 是否相等，而要看竖向范围有没有交集（换行后一上一下 → 没有交集）
            Rectangle leftBounds = left.Bounds;
            Rectangle rightBounds = right.Bounds;
            int top = Math.Max(leftBounds.Top, rightBounds.Top);
            int bottom = Math.Min(leftBounds.Bottom, rightBounds.Bottom);

            if (bottom - top < 8)
            {
                return;
            }

            int gap = rightBounds.Left - leftBounds.Right;

            if (gap < 4)
            {
                return;
            }

            int x = leftBounds.Right + gap / 2;

            using (Pen pen = new Pen(PreviewGroupLineColor, 1F))
            {
                graphics.DrawLine(pen, x, top + 2, x, bottom - 2);
            }
        }

        /// <summary>画布：页面纸面的阴影 / 细边框 + 下沿分隔线（状态栏上沿）。</summary>
        private void PnlCanvas_Paint(object sender, PaintEventArgs e)
        {
            int width = pnlCanvas.ClientSize.Width;
            int height = pnlCanvas.ClientSize.Height;

            if (width <= 0 || height <= 0)
            {
                return;
            }

            if (picPage != null && picPage.Width > 0 && picPage.Height > 0)
            {
                Rectangle page = picPage.Bounds;

                // 页面完全滚出可视区时什么都不画（省掉看不见的绘制）
                if (page.Right > 0 && page.Bottom > 0 && page.Left < width && page.Top < height)
                {
                    DrawPageShadow(e.Graphics, page);
                    DrawPageFrame(e.Graphics, page);
                }

                _paintedPageBounds = GetPageChromeBounds();
            }

            using (Pen pen = new Pen(PreviewDividerColor, 1F))
            {
                e.Graphics.DrawLine(pen, 0, height - 1, width, height - 1);
            }
        }

        /// <summary>
        /// 页面纸面的柔和阴影：从内到外 4 层 1 像素矩形，透明度逐层变小，
        /// 整体比页面往下偏一点（看起来像纸浮在灰色台面上）。
        /// </summary>
        /// <param name="graphics">画布的绘图面。</param>
        /// <param name="page">页面在画布客户区里的位置（<c>picPage.Bounds</c>，已含滚动偏移）。</param>
        private static void DrawPageShadow(Graphics graphics, Rectangle page)
        {
            SmoothingMode previous = graphics.SmoothingMode;

            graphics.SmoothingMode = SmoothingMode.None;

            try
            {
                for (int ring = PreviewPageShadowLayers; ring >= 1; ring--)
                {
                    int alpha = PreviewPageShadowAlphas[ring - 1];

                    Rectangle layer = new Rectangle(
                        page.Left - ring,
                        page.Top - ring + ring / 2,
                        page.Width + ring * 2,
                        page.Height + ring * 2);

                    using (Pen pen = new Pen(Color.FromArgb(alpha, PreviewPageShadowColor), 1F))
                    {
                        graphics.DrawRectangle(pen, layer);
                    }
                }
            }
            finally
            {
                graphics.SmoothingMode = previous;
            }
        }

        /// <summary>
        /// 页面纸面的 1 像素细边框：四条边都画在页面<b>外侧</b>，不压到 PDF 内容
        /// （设计器里的 <c>BorderStyle.FixedSingle</c> 是系统深灰、还会占掉 1 像素客户区，所以改在这里画）。
        /// </summary>
        /// <param name="graphics">画布的绘图面。</param>
        /// <param name="page">页面在画布客户区里的位置。</param>
        private static void DrawPageFrame(Graphics graphics, Rectangle page)
        {
            using (Pen pen = new Pen(PreviewPageBorderColor, 1F))
            {
                graphics.DrawLine(pen, page.Left - 1, page.Top - 1, page.Right, page.Top - 1);
                graphics.DrawLine(pen, page.Left - 1, page.Bottom, page.Right, page.Bottom);
                graphics.DrawLine(pen, page.Left - 1, page.Top - 1, page.Left - 1, page.Bottom);
                graphics.DrawLine(pen, page.Right, page.Top - 1, page.Right, page.Bottom);
            }
        }

        /// <summary>页面纸面连同阴影在画布上占的区域（页面移动时用它擦掉旧阴影）。</summary>
        private Rectangle GetPageChromeBounds()
        {
            if (picPage == null)
            {
                return Rectangle.Empty;
            }

            int margin = PreviewPageShadowLayers + 1;

            return Rectangle.Inflate(picPage.Bounds, margin, margin);
        }

        /// <summary>
        /// 纸面在画布里的位置 / 大小变了（换页、缩放、居中、滚动）：把旧位置和新位置的阴影都重画一遍，
        /// 否则滚动或缩放后会留下一条「影子残影」。
        /// </summary>
        private void PicPage_BoundsChanged(object sender, EventArgs e)
        {
            if (pnlCanvas == null || pnlCanvas.IsDisposed)
            {
                return;
            }

            Rectangle current = GetPageChromeBounds();
            Rectangle dirty = Rectangle.Union(current, _paintedPageBounds);

            _paintedPageBounds = current;

            if (dirty.Width > 0 && dirty.Height > 0)
            {
                // 只失效「页面 + 阴影」这一圈：页面本身是子控件（不会被父控件的重绘盖掉），不会闪
                pnlCanvas.Invalidate(dirty);
            }
        }

        /// <summary>
        /// 还没打开 PDF 时，在空白纸面上写一句浅灰提示（标题 + 一行说明），
        /// 免得画面上只有一块白板、看不出是「没选文件」还是「加载失败」。
        /// </summary>
        private void PicPage_PaintEmptyHint(object sender, PaintEventArgs e)
        {
            if (_document != null || picPage.Image != null || picPage.Width < 160 || picPage.Height < 120)
            {
                return;
            }

            // 纸面可能比可视区大（上一份 PDF 是大幅面、关掉之后）：提示画在「看得见的那一块」中央
            Rectangle bounds = GetEmptyHintBounds();
            int centerY = bounds.Top + bounds.Height / 2;

            using (Font titleFont = new Font(picPage.Font.FontFamily, 13F, FontStyle.Regular, GraphicsUnit.Point))
            using (Font hintFont = new Font(picPage.Font.FontFamily, 9F, FontStyle.Regular, GraphicsUnit.Point))
            using (StringFormat format = new StringFormat())
            using (Brush titleBrush = new SolidBrush(PreviewEmptyHintColor))
            using (Brush hintBrush = new SolidBrush(PreviewEmptyHintSubColor))
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;

                e.Graphics.DrawString(UiText.T("尚未选择 PDF"), titleFont, titleBrush,
                    new Rectangle(bounds.Left, centerY - 42, bounds.Width, 40), format);

                e.Graphics.DrawString(
                    UiText.P("在【分类结果】里选中一行即可预览", "「分類結果」で行を選ぶとここに表示されます"),
                    hintFont, hintBrush, new Rectangle(bounds.Left, centerY, bounds.Width, 30), format);
            }
        }

        /// <summary>
        /// 空白页提示的绘制范围：纸面与画布可视区的交集（单位 = <c>picPage</c> 客户区坐标），
        /// 纸面比可视区大时也能把提示画在正中间。
        /// </summary>
        private Rectangle GetEmptyHintBounds()
        {
            Rectangle bounds = picPage.ClientRectangle;

            if (pnlCanvas == null)
            {
                return bounds;
            }

            Rectangle pageOnScreen = picPage.RectangleToScreen(bounds);
            Rectangle canvasOnScreen = pnlCanvas.RectangleToScreen(pnlCanvas.ClientRectangle);
            Rectangle overlap = Rectangle.Intersect(pageOnScreen, canvasOnScreen);

            if (overlap.Width <= 0 || overlap.Height <= 0)
            {
                return bounds;
            }

            Point topLeft = picPage.PointToClient(new Point(overlap.Left, overlap.Top));

            return new Rectangle(topLeft, overlap.Size);
        }
    }
}
