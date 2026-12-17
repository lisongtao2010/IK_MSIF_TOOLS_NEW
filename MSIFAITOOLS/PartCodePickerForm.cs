using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using MSIFAITOOLS.Services;

namespace MSIFAITOOLS
{
    /// <summary>
    /// 「部品コード」被选中时的回调（参数 = 要写进单元格的值；空串 = 清空这一格）。
    /// </summary>
    /// <param name="partCode">选中的部品コード（列表里没有的值则是手工输入的内容）。</param>
    internal delegate void PartCodePickedHandler(string partCode);

    /// <summary>
    /// 「选择部品コード」窗口：由部品基本信息画面（<see cref="PartBasicInfoForm"/>）
    /// 点「部品コード」单元格时打开，做成和「选择部材名」窗口（<see cref="MemberNamePickerForm"/>）
    /// 一样的输入法候选面板——<b>非模态</b>，按<b>部品名</b>检索部品コード。
    ///
    /// <para>
    /// <b>外观</b>（<c>PartCodePickerForm.Style.cs</c>）：和「选择部材名」面板相同——
    /// 无标题栏的白色浮窗（1px 细边框 + 系统投影）、顶部灰色圆角检索框（放大镜 + 灰色提示文字）、
    /// 中间是带编号的候补一览（<b>双列、每列 10 行</b>，选中行浅蓝、悬停行浅灰）、底部一行状态和关闭。
    /// 位置由主画面（<see cref="PartBasicInfoForm"/>）按点到的「部品コード」单元格摆放
    /// （<see cref="WindowLayoutHelper.PlacePopupNextToCell"/>），落在这一格的右下方、不遮挡选中的行。
    /// </para>
    ///
    /// <para>
    /// <b>候选顺序</b>（数字越小越靠前；打开窗口时按 1 就是第 ① 项）：
    /// ① 部材 mapping（SQL Server <c>MSIF.dbo.DL_BuhinBuzaiMapping</c>，
    ///    <see cref="BuhinBuzaiMappingCatalog.GetBuhinCdsByBuhinName"/>）里<b>这一行的「部品名」</b>
    ///    对应的部品CD（以前用过的部品，最可信；连不上服务器时用本机表兜底）；
    /// ② 部品マスタ（<c>部品マスタ\Tbl_部品マスタ.csv</c>，<see cref="CmdPartMasterIndex.FindByPartName"/>）里
    ///    <b>这一行的「部品名」</b>对应的部品コード（带材質 / 色）；
    /// ③ 这一格现在的值（方便改回原值）。
    /// 去重按部品コード（不分全角 / 半角、忽略空白 / 大小写）。
    /// <b>不列出全部记录</b>：开窗时只显示上面 ①～③ 这些和这一行有关的候选，<b>不会</b>把
    /// 部品マスタ 的全部部品コード 摊出来（几千条）。要挑别的部品就在顶部输入框里
    /// <b>输入部品名 检索部品コード</b>，有命中时才把
    /// 部品マスタ（<c>部品マスタ\Tbl_部品マスタ.csv</c>，<see cref="CmdPartMasterIndex.Entries"/>）
    /// 的明细加进列表。
    /// </para>
    ///
    /// <para>
    /// <b>检索 / 手工输入</b>：顶部输入框打字就按关键字过滤——<b>部品名</b>（或部品コード）里包含关键字
    /// （<see cref="MemberPartCatalogLoader.NormalizeKey"/>，半角 / 全角カナ、全角 / 半角英数、空白、
    /// 大小写都算一样）。输入框为空时只显示 ①～③ 的推荐项；没有候选时列表中间显示提示
    /// （没输关键字 = 提示「输入部品名 检索部品コード」，输了但没命中 = 提示没有匹配的部品コード）。
    /// 列表里没有的值直接打在输入框里按 <c>Enter</c> 写入；
    /// 输入框是空的时按 <c>Enter</c> 会先确认是否清空这一格。
    /// </para>
    ///
    /// <para>
    /// <b>按编号写入 / 分页 / 键盘</b>：和「选择部材名」窗口完全一致——
    /// 两列候选项前面都带<b>连续序号</b>（编号 = 这条记录的整体位置）；
    /// 数字键 <c>1</c>～<c>9</c>（<c>0</c> = 本页左列第 10 项）始终写<b>本页左列</b>对应位置的部品コード；
    /// 右列的项用鼠标单击，或按 <c>←</c> / <c>→</c> 移过去再按 <c>Enter</c>；
    /// 每页 20 项、翻页前进 10 项（<c>PageUp</c> / <c>PageDown</c>、<c>↑</c> / <c>↓</c> 到页首 / 页尾、
    /// 鼠标滚轮、底部 <c>‹</c> <c>›</c> 按钮）。
    /// </para>
    ///
    /// <para>
    /// <b>写完自动跳到下一行</b>：写进这一格之后，主画面会把选择移到<b>下一行的「部品コード」</b>
    /// 并把写入目标 / 推荐项换成那一行的「部品名」对应的部品コード，可以一行一行往下填
    /// （见 <see cref="PartBasicInfoForm.MoveToNextRowPartCodeCell"/>）。
    /// </para>
    /// </summary>
    internal sealed partial class PartCodePickerForm : Form
    {
        /// <summary>能用数字键选的最多项数（1～9；第 10 项用 <c>0</c>）。</summary>
        private const int MaxShortcutNumber = 9;

        /// <summary>双列显示：一列放 10 行（左列正好对应数字键 1～9 / 0）。</summary>
        private const int RowsPerColumn = MaxShortcutNumber + 1;

        /// <summary>一览固定两列（左列 = 第 1～10 项，右列 = 第 11～20 项）。</summary>
        private const int ColumnCount = 2;

        /// <summary>一页最多显示几项：<see cref="ColumnCount"/> 列 × 每列 <see cref="RowsPerColumn"/> 项 = 20 项。</summary>
        private const int PageSize = RowsPerColumn * ColumnCount;

        /// <summary>翻页步长：每次只前进 / 后退 10 项（半页，与「选择部材名」窗口一致）。</summary>
        private const int PageStep = RowsPerColumn;

        /// <summary>「已写入」那行文字的正常颜色（Google 输入法面板的灰字）。</summary>
        private static readonly Color PreviewNormalColor = Color.FromArgb(95, 99, 104);

        /// <summary>「已写入」那行文字在值为空（清空了单元格）时的颜色。</summary>
        private static readonly Color PreviewEmptyColor = Color.FromArgb(217, 48, 37);

        /// <summary>
        /// 一条候选：部品コード + 部品名（+ 材質 / 色）。
        /// 列表里存的就是这个对象，画的时候显示 <see cref="DisplayText"/>，写入时只取 <see cref="PartCode"/>。
        /// </summary>
        private sealed class PartCodeCandidate
        {
            public PartCodeCandidate(string partCode, string partName, string material, string color)
            {
                PartCode = (partCode ?? string.Empty).Trim();
                PartName = (partName ?? string.Empty).Trim();
                Material = (material ?? string.Empty).Trim();
                Color = (color ?? string.Empty).Trim();
                CodeKey = MemberPartCatalogLoader.NormalizeKey(PartCode);
                PartNameKey = MemberPartCatalogLoader.NormalizeKey(PartName);
            }

            /// <summary>部品コード（写进单元格的值）。</summary>
            public string PartCode { get; private set; }

            /// <summary>部品名（检索用，也显示在部品コード 后面）。</summary>
            public string PartName { get; private set; }

            /// <summary>材質（部品マスタ 第 3 列，可为空）。</summary>
            public string Material { get; private set; }

            /// <summary>色（部品マスタ 第 4 列，可为空）。</summary>
            public string Color { get; private set; }

            /// <summary>部品コード 的归一化键（去重用，也用于过滤）。</summary>
            public string CodeKey { get; private set; }

            /// <summary>部品名 的归一化键（过滤用）。</summary>
            public string PartNameKey { get; private set; }

            /// <summary>列表里显示的整行文字：部品コード + 部品名（有材質 / 色 时附在后面）。</summary>
            public string DisplayText
            {
                get
                {
                    string detail = PartName;

                    if (Material.Length > 0 || Color.Length > 0)
                    {
                        string mark = Material;

                        if (Material.Length > 0 && Color.Length > 0)
                        {
                            mark += "/";
                        }

                        mark += Color;
                        detail = detail.Length == 0
                            ? "[" + mark + "]"
                            : detail + "  [" + mark + "]";
                    }

                    return detail.Length == 0 ? PartCode : PartCode + "  " + detail;
                }
            }

            /// <summary>非自绘时（无障碍 / 调试）也显示和列表一样的整行文字。</summary>
            public override string ToString()
            {
                return DisplayText;
            }
        }

        /// <summary>
        /// 当前目标行的推荐候选（① 部材 mapping 的部品CD → ② 部品マスタ 里同一个部品名 的明细
        /// → ③ 这一格现在的值；<b>不含</b> 部品マスタ 全部明细）。
        /// </summary>
        private readonly List<PartCodeCandidate> _items = new List<PartCodeCandidate>();

        /// <summary>
        /// 现在显示在列表里的候选项：输入框为空时就是 <see cref="_items"/>（推荐项），
        /// 输入了检索关键字时再加上命中的 <see cref="_masterCandidates"/>（推荐项在前，顺序不变）。
        /// </summary>
        private readonly List<PartCodeCandidate> _filtered = new List<PartCodeCandidate>();

        /// <summary>
        /// 部品マスタ 全部明细（按 CSV 顺序，构造时建一次；换行时复用，不重新读盘）。
        /// <b>开窗时不列出来</b>：只在输入框里输入部品名 检索部品コード 时，命中的才加进 <see cref="_filtered"/>。
        /// </summary>
        private readonly List<PartCodeCandidate> _masterCandidates = new List<PartCodeCandidate>();

        /// <summary>上一次检索用的归一化关键字（空串 = 没输入关键字：只显示推荐项，不查部品マスタ 全部）。</summary>
        private string _filterKey = string.Empty;

        /// <summary>部品マスタ 索引（部品名 → 部品コード、全部明细；可为 <c>null</c>）。</summary>
        private readonly CmdPartMasterIndex _partMaster;

        /// <summary>现在显示的是第几页（从 0 开始；0 = 第 1～20 项，1 = 第 11～30 项）。</summary>
        private int _pageIndex;

        /// <summary>选中项现在在左列还是右列（0 = 左列，1 = 右列），只给 <c>←</c> / <c>→</c> 换列用。</summary>
        private int _activeColumn;

        /// <summary>写入目标单元格当前的值：列表里预先选中这一项，方便看清「改的是哪一格」。</summary>
        private string _currentValue = string.Empty;

        /// <summary>这次要写入的那一行的「部品名」（<c>colPartName</c>）：推荐项按它查。</summary>
        private string _partName = string.Empty;

        /// <summary>部材 mapping 没读进内存的原因（成功时为空串；只写在状态行，不弹窗）。</summary>
        private string _buzaiError = string.Empty;

        /// <summary>部材 mapping 用的是本机表（SQLite）而不是 SQL Server：只在状态行提示一句。</summary>
        private bool _buzaiLocalFallback;

        /// <summary>部品マスタ 里一条部品コード 也没有（文件找不到 / 读不了）：只在状态行提示一句。</summary>
        private bool _masterEmpty;

        /// <summary>输入框上的操作提示（编号键 / Enter 的用法）。</summary>
        private readonly ToolTip _hintToolTip = new ToolTip();

        /// <summary>
        /// 创建「选择部品コード」窗口。
        /// </summary>
        /// <param name="partMaster">部品マスタ 索引（可为 <c>null</c>：候选只剩部材 mapping + 原值）。</param>
        /// <param name="currentValue">「部品コード」单元格当前的值。</param>
        /// <param name="partName">同一行的「部品名」（<c>colPartName</c>；空 = 不知道：只显示这一格现在的值，其余靠输入部品名 检索）。</param>
        public PartCodePickerForm(CmdPartMasterIndex partMaster, string currentValue, string partName)
        {
            InitializeComponent();

            // 高度固定（一览正好两列 × 每列 10 行，下面不留空白）：只允许左右拖宽
            MinimumSize = new Size(MinimumSize.Width, Height);

            // 位置由主画面按点到的「部品コード」单元格算（WindowLayoutHelper.PlacePopupNextToCell）
            StartPosition = FormStartPosition.Manual;

            // 没有候选项时的提示标签要盖在列表上面（设计器里它加在列表后面，z-order 在列表之下）
            lblListHint.BringToFront();

            // 按钮 / 标签等文字的中日切换（见 Services\UiLocalization.cs）
            UiLocalization.Attach(this);

            _partMaster = partMaster;
            _currentValue = currentValue == null ? string.Empty : currentValue.Trim();
            _partName = partName == null ? string.Empty : partName.Trim();

            UiLocalization.SetToolTip(_hintToolTip, txtFilter,
                "输入部品名 检索部品コード（打开时只列出这一行的推荐项，不列出全部记录）；按 1～9（0 = 第 10 项）写入本页左列；←→ 移动选中项，↑↓ 换候选项，Enter 写入。\n" +
                "每页 20 项（两列 × 10 行），翻页前进 10 项（第 2 页从第 11 项开始）：PageUp / PageDown（或 ↑↓ 走到页首 / 页尾、鼠标滚轮、底部 ‹ ›）翻页。");
            UiLocalization.SetToolTip(_hintToolTip, btnPrevPage, "上一页（PageUp / 滚轮往上 / 在页首再按 ↑）");
            UiLocalization.SetToolTip(_hintToolTip, btnNextPage, "下一页（PageDown / 滚轮往下 / 在页尾再按 ↓）");

            // 检索框的灰色提示不是控件文字，语言切换时单独重写一次
            UiText.LanguageChanged += PartCodePicker_LanguageChanged;
            FormClosed += PartCodePicker_FormClosed;

            BuildMasterCandidates();
            LoadItems();
            ApplyFilter(string.Empty);
            ShowTargetHint();
        }

        /// <summary>
        /// 选好部品コード 时触发：主画面收到后立刻写回「部品コード」单元格（本窗口不关闭，可以接着选）。
        /// </summary>
        public event PartCodePickedHandler PartCodePicked;

        /// <summary>
        /// 切换「要写入的目标单元格」并更新这一行的<b>部品名</b>
        /// （主画面点了另一行的「部品コード」/ 写完自动跳到下一行时调用）：
        /// 列表里会把这一格现在的值预先选中，推荐项换成这一行的部品名 对应的部品コード。
        /// </summary>
        /// <param name="currentValue">目标单元格当前的值（可为 <c>null</c>）。</param>
        /// <param name="partName">同一行的「部品名」（可为 <c>null</c> / 空）。</param>
        public void SetTarget(string currentValue, string partName)
        {
            _currentValue = currentValue == null ? string.Empty : currentValue.Trim();
            _partName = partName == null ? string.Empty : partName.Trim();

            LoadItems();
            ApplyFilter(txtFilter.Text);
            ShowTargetHint();
        }


        /// <summary>把部品マスタ 的全部明细（按 CSV 顺序）建成候选缓存（整窗口生命周期只建一次）。</summary>
        private void BuildMasterCandidates()
        {
            _masterCandidates.Clear();

            if (_partMaster != null)
            {
                foreach (CmdPartMasterEntry entry in _partMaster.Entries)
                {
                    if (entry == null || string.IsNullOrWhiteSpace(entry.PartCode))
                    {
                        continue;
                    }

                    _masterCandidates.Add(new PartCodeCandidate(
                        entry.PartCode, entry.PartName, entry.Material, entry.Color));
                }
            }

            _masterEmpty = _masterCandidates.Count == 0;
        }

        /// <summary>
        /// 组装候选项（<b>只有和这一行有关的推荐项</b>，不列 部品マスタ 全部）：
        /// 这一行「部品名」的部材 mapping 部品CD → 部品マスタ 里同一个部品名 的明细 →
        /// 这一格现在的值（按部品コード 去重，先到先得）。
        /// 要挑别的部品：在输入框里输入部品名 检索部品コード（见 <see cref="ApplyFilter"/>）。
        /// </summary>
        private void LoadItems()
        {
            _items.Clear();
            _buzaiError = string.Empty;
            _buzaiLocalFallback = false;

            HashSet<string> seenCodes = new HashSet<string>(StringComparer.Ordinal);

            if (_partName.Length > 0)
            {
                // ① 部材 mapping（以前用过的部品CD）：只查内存，不连数据库
                if (BuhinBuzaiMappingCatalog.IsLoaded)
                {
                    _buzaiLocalFallback = BuhinBuzaiMappingCatalog.IsLocalFallback;

                    foreach (string code in BuhinBuzaiMappingCatalog.GetBuhinCdsByBuhinName(_partName))
                    {
                        AddItem(seenCodes, new PartCodeCandidate(code, _partName, string.Empty, string.Empty));
                    }
                }
                else
                {
                    _buzaiError = BuhinBuzaiMappingCatalog.LastError;
                }

                // ② 部品マスタ 里同一个部品名 的明细（带材質 / 色）
                if (_partMaster != null)
                {
                    foreach (CmdPartMasterEntry entry in _partMaster.FindByPartName(_partName))
                    {
                        if (entry != null && !string.IsNullOrWhiteSpace(entry.PartCode))
                        {
                            AddItem(seenCodes, new PartCodeCandidate(
                                entry.PartCode, entry.PartName, entry.Material, entry.Color));
                        }
                    }
                }
            }

            // ③ 这一格现在的值（方便改回原值）
            if (_currentValue.Length > 0)
            {
                CmdPartMasterEntry currentEntry;

                if (_partMaster != null && _partMaster.TryGet(_currentValue, out currentEntry))
                {
                    AddItem(seenCodes, new PartCodeCandidate(
                        currentEntry.PartCode, currentEntry.PartName,
                        currentEntry.Material, currentEntry.Color));
                }
                else
                {
                    AddItem(seenCodes, new PartCodeCandidate(
                        _currentValue, _partName, string.Empty, string.Empty));
                }
            }

            // 部品マスタ 全部明细（_masterCandidates）不放进这里：开窗时不列出来，
            // 只有输入了检索关键字才在 ApplyFilter 里按命中加进列表。
        }

        /// <summary>把一条候选加进 <see cref="_items"/>（部品コード 已存在时跳过）。</summary>
        /// <param name="seenCodes">已经加过的部品コード 键。</param>
        /// <param name="candidate">要加的候选。</param>
        private void AddItem(HashSet<string> seenCodes, PartCodeCandidate candidate)
        {
            if (candidate == null || candidate.PartCode.Length == 0 || candidate.CodeKey.Length == 0)
            {
                return;
            }

            if (seenCodes.Add(candidate.CodeKey))
            {
                _items.Add(candidate);
            }
        }

        /// <summary>
        /// 刷新底部提示：还没写入时显示「目标格现在是什么」+ 数据源状态，
        /// 方便确认改的是哪一格（写入之后由 <see cref="UpdatePreview"/> 换成「已写入：…」）。
        /// </summary>
        private void ShowTargetHint()
        {
            lblPreview.ForeColor = PreviewNormalColor;

            string text = _currentValue.Length == 0
                ? "这一格现在是空的"
                : "这一格现在是：" + _currentValue;

            if (_buzaiError.Length > 0)
            {
                text += "（部材 mapping 连不上，没有以前用过的部品CD）";
            }
            else if (_buzaiLocalFallback)
            {
                text += "（部材 mapping 用的是本机缓存）";
            }
            else if (_masterEmpty)
            {
                text += "（部品マスタ 里没有部品コード 候选）";
            }

            UiLocalization.SetText(lblPreview, text);
        }

        /// <summary>统一弹窗：标题 / 正文都按当前语言翻译（正文里的动态部分由对照表的模板匹配处理）。</summary>
        private DialogResult ShowMessage(string message, string caption,
            MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton defaultButton)
        {
            return MessageBox.Show(this, UiText.Translate(message), UiText.T(caption),
                buttons, icon, defaultButton);
        }

        /// <summary>窗口显示时把焦点放到过滤框（直接打字就是搜索）。</summary>
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);

            txtFilter.Focus();
            txtFilter.SelectAll();
        }


        /// <summary>
        /// 按编号写入（<c>1</c>～<c>9</c> → <b>本页左列</b>第 1～9 项，<c>0</c> → 第 10 项）：
        /// 这一页左列没有这一项时返回 false（这次按键当普通输入处理）。
        /// </summary>
        /// <param name="number">数字键的数值（0～9）。</param>
        /// <returns>true = 已写入；false = 本页左列没有这个位置的项。</returns>
        private bool PickByNumber(int number)
        {
            int row = number == 0 ? MaxShortcutNumber : number - 1;
            int index = row;

            if (index < 0 || index >= lstNames.Items.Count)
            {
                return false;
            }

            lstNames.SelectedIndex = index;
            _activeColumn = 0;
            EnsureRowVisible(index);

            Pick(GetItemValue(lstNames.Items[index]));

            return true;
        }

        /// <summary>
        /// 选中项现在在哪一列（0 = 左列，1 = 右列），给 <c>←</c> / <c>→</c> 换列用。
        /// <b>数字键不看这个值</b>（始终选本页左列第 1～10 项）。
        /// </summary>
        private int SelectedColumn
        {
            get
            {
                return _activeColumn < 0 ? 0 : (_activeColumn >= ColumnCount ? ColumnCount - 1 : _activeColumn);
            }
        }

        /// <summary>
        /// <c>Enter</c> = 写入：列表里有选中项就写选中项；没有选中项就把输入框里的文字当部品コード 写进去
        /// （列表里没有的值走这条路）。输入框是空的时先确认（= 清空这一格）。
        /// </summary>
        private void Commit()
        {
            if (lstNames.SelectedIndex >= 0 && lstNames.SelectedIndex < lstNames.Items.Count)
            {
                Pick(GetItemValue(lstNames.Items[lstNames.SelectedIndex]));

                return;
            }

            string custom = txtFilter.Text.Trim();

            if (custom.Length == 0 &&
                ShowMessage(
                    "输入框是空的：按 Enter 会清空主画面这一格。\n\n要清空吗？",
                    "确认清空", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }

            Pick(custom);
        }

        /// <summary>
        /// 按过滤关键字重新筛候选项，然后从第 1 页开始显示。
        /// <para>
        /// <b>关键字为空</b>（刚打开窗口）：只显示 <see cref="_items"/>（这一行的推荐项），
        /// <b>不列 部品マスタ 全部</b>；
        /// <b>关键字非空</b>：在推荐项 + 部品マスタ 全部（<see cref="_masterCandidates"/>）里检索，
        /// 命中的按「推荐项在前、部品マスタ 明细在后」去重合并。
        /// </para>
        /// <para>
        /// 关键字按 <see cref="MemberPartCatalogLoader.NormalizeKey"/> 归一化后，
        /// 在<b>部品名</b> 或 <b>部品コード</b> 里找子串（半角 / 全角カナ、全角 / 半角英数、空白、大小写都算一样）。
        /// </para>
        /// </summary>
        private void ApplyFilter(string keyword)
        {
            string filter = keyword == null ? string.Empty : keyword.Trim();
            string filterKey = MemberPartCatalogLoader.NormalizeKey(filter);

            _filterKey = filterKey;
            _filtered.Clear();

            foreach (PartCodeCandidate item in _items)
            {
                if (filterKey.Length > 0 && !MatchesKeyword(item, filterKey))
                {
                    continue;
                }

                _filtered.Add(item);
            }

            // 部品マスタ 全部：只在输入了检索关键字之后才查（开窗时只显示推荐项，不列出全部记录）
            if (filterKey.Length > 0)
            {
                HashSet<string> seenCodes = new HashSet<string>(StringComparer.Ordinal);

                foreach (PartCodeCandidate item in _filtered)
                {
                    seenCodes.Add(item.CodeKey);
                }

                foreach (PartCodeCandidate candidate in _masterCandidates)
                {
                    if (seenCodes.Contains(candidate.CodeKey) || !MatchesKeyword(candidate, filterKey))
                    {
                        continue;
                    }

                    seenCodes.Add(candidate.CodeKey);
                    _filtered.Add(candidate);
                }
            }

            // 过滤条件一变就回到第 1 页：按 1 永远是这一页的第 1 号候选
            _pageIndex = 0;

            ShowPage();
        }

        /// <summary>这条候选的<b>部品名</b> 或 <b>部品コード</b> 里是否包含检索关键字（都已归一化）。</summary>
        /// <param name="item">候选项。</param>
        /// <param name="filterKey">归一化后的检索关键字（非空）。</param>
        /// <returns>true = 命中。</returns>
        private static bool MatchesKeyword(PartCodeCandidate item, string filterKey)
        {
            return item.PartNameKey.IndexOf(filterKey, StringComparison.Ordinal) >= 0
                || item.CodeKey.IndexOf(filterKey, StringComparison.Ordinal) >= 0;
        }

        /// <summary>
        /// 列表里一项都没有时在中间显示提示（否则看不出是「没有候选」还是「卡住了」）：
        /// 没输关键字 = 提示「输入部品名 检索部品コード」；输了但没命中 = 提示没有匹配的部品コード。
        /// </summary>
        private void UpdateListHint()
        {
            if (_filtered.Count > 0)
            {
                lblListHint.Visible = false;

                return;
            }

            UiLocalization.SetText(lblListHint, _filterKey.Length == 0
                ? "输入部品名 检索部品コード"
                : "没有匹配的部品コード。按 Enter 把输入框里的内容直接写入");
            lblListHint.Visible = true;
        }

        /// <summary>
        /// 一共几页（至少 1 页：没有候选项时显示「1/1」）。
        /// 翻页只前进 <see cref="PageStep"/> 项，所以最后一页要能覆盖到最后一条。
        /// </summary>
        private int PageCount
        {
            get
            {
                if (_filtered.Count <= PageSize)
                {
                    return 1;
                }

                return 1 + ((_filtered.Count - PageSize + PageStep - 1) / PageStep);
            }
        }

        /// <summary>
        /// 把当前页的候选项放进列表（最多 <see cref="PageSize"/> 项 = 两列 × 每列 10 项），并刷新底部的页码和翻页按钮。
        /// 这一页从整体第 <c>_pageIndex * <see cref="PageStep"/> + 1</c> 项开始（第 1 页 1～20、第 2 页 11～30……）。
        /// </summary>
        private void ShowPage()
        {
            int pages = PageCount;

            if (_pageIndex >= pages)
            {
                _pageIndex = pages - 1;
            }

            if (_pageIndex < 0)
            {
                _pageIndex = 0;
            }

            int start = _pageIndex * PageStep;

            lstNames.BeginUpdate();

            try
            {
                lstNames.Items.Clear();

                // 换页时把上一页的选中项清掉
                lstNames.SelectedIndex = -1;
                _hoverIndex = -1;
                _activeColumn = 0;

                for (int index = start; index < _filtered.Count && index < start + PageSize; index++)
                {
                    lstNames.Items.Add(_filtered[index]);
                }
            }
            finally
            {
                lstNames.EndUpdate();
            }

            // 每页不超过 20 项（两列 × 10 行），列表高度正好放得下 → 不需要上下滚动
            lstNames.TopIndex = 0;

            lblPage.Text = (_pageIndex + 1).ToString() + "/" + pages.ToString();
            btnPrevPage.Enabled = _pageIndex > 0;
            btnNextPage.Enabled = _pageIndex < pages - 1;

            // 没有任何候选项时在列表中间显示提示（输入部品名 检索部品コード / 没有匹配）
            UpdateListHint();

            SelectCurrentValue();
        }


        /// <summary>
        /// 翻页（<c>PageUp</c> / <c>PageDown</c>、<c>↑</c> 到页首 / <c>↓</c> 到页尾时，鼠标滚轮、底部 ‹ ›）。
        /// 翻页只前进 / 后退 10 项，选中项落在新出现的那一半（与「选择部材名」窗口一致）。
        /// </summary>
        /// <param name="delta">-1 = 上一页，+1 = 下一页。</param>
        /// <returns>true = 真的翻页了（已经到第一页 / 最后一页时返回 false，什么都不做）。</returns>
        private bool ChangePage(int delta)
        {
            if (delta == 0)
            {
                return false;
            }

            int target = _pageIndex + delta;

            if (target < 0 || target >= PageCount)
            {
                return false;
            }

            _pageIndex = target;
            ShowPage();

            if (lstNames.Items.Count == 0)
            {
                return true;
            }

            // 往下翻选新页左列第 1 项，往上翻选新页左列最后一项
            int selected = delta > 0
                ? (lstNames.Items.Count > PageStep ? PageStep : 0)
                : (lstNames.Items.Count > PageStep ? PageStep - 1 : lstNames.Items.Count - 1);

            lstNames.SelectedIndex = selected;
            _activeColumn = lstNames.SelectedIndex / RowsPerColumn;
            EnsureRowVisible(lstNames.SelectedIndex);

            return true;
        }

        /// <summary>底部【‹】：上一页（和 PageUp / 滚轮往上一样）。</summary>
        private void BtnPrevPage_Click(object sender, EventArgs e)
        {
            ChangePage(-1);
            txtFilter.Focus();
            txtFilter.SelectAll();
        }

        /// <summary>底部【›】：下一页（和 PageDown / 滚轮往下一样）。</summary>
        private void BtnNextPage_Click(object sender, EventArgs e)
        {
            ChangePage(1);
            txtFilter.Focus();
            txtFilter.SelectAll();
        }

        /// <summary>
        /// 这一项前面的编号：两列都有，是整体位置（跨页连续、同一条记录编号不变）：
        /// 第 1 页左列 1～10 / 右列 11～20；第 2 页左列 11～20 / 右列 21～30……
        /// </summary>
        /// <param name="index">这一项在当前页里的位置（从 0 开始，0～19）。</param>
        /// <returns>编号文字；超出这一页范围时为空串。</returns>
        private string ShortcutNumber(int index)
        {
            if (index < 0 || index >= PageSize)
            {
                return string.Empty;
            }

            return ((_pageIndex * PageStep) + index + 1).ToString();
        }

        /// <summary>取一项对应的部品コード（列表里存的是 <see cref="PartCodeCandidate"/>）。</summary>
        /// <param name="item">列表项。</param>
        private static string GetItemValue(object item)
        {
            PartCodeCandidate candidate = item as PartCodeCandidate;

            if (candidate != null)
            {
                return candidate.PartCode;
            }

            return item as string ?? string.Empty;
        }

        /// <summary>取一项在列表里显示的整行文字（部品コード + 部品名）。</summary>
        /// <param name="item">列表项。</param>
        private static string GetItemDisplayText(object item)
        {
            PartCodeCandidate candidate = item as PartCodeCandidate;

            return candidate != null ? candidate.DisplayText : (item as string ?? string.Empty);
        }

        /// <summary>
        /// 把这一页里等于目标单元格当前值的那一项选中（这一页没有它就清空选择）。
        /// 不滚动列表：列表顶部始终是这一页的第 1 号候选，数字键和编号才对得上。
        /// </summary>
        private void SelectCurrentValue()
        {
            lstNames.ClearSelected();

            if (_currentValue.Length == 0)
            {
                return;
            }

            for (int index = 0; index < lstNames.Items.Count; index++)
            {
                if (string.Equals(GetItemValue(lstNames.Items[index]), _currentValue,
                    StringComparison.OrdinalIgnoreCase))
                {
                    lstNames.SelectedIndex = index;

                    return;
                }
            }
        }

        /// <summary>
        /// 把一个值交给主画面写入（<paramref name="value"/> 为空串 = 清空这一格），并刷新底部提示；
        /// 写完让列表的选中项跟写入的值保持一致（手工输入的值不在列表里时就没有选中项）。
        /// </summary>
        /// <param name="value">要写进「部品コード」单元格的值。</param>
        private void Pick(string value)
        {
            _currentValue = value == null ? string.Empty : value.Trim();

            UpdatePreview();
            SelectCurrentValue();

            PartCodePickedHandler handler = PartCodePicked;

            if (handler != null)
            {
                handler(_currentValue);
            }
        }

        /// <summary>刷新底部「已写入」那行（空值用红色提示已经清空这一格）。</summary>
        private void UpdatePreview()
        {
            bool empty = _currentValue.Length == 0;

            UiLocalization.SetText(lblPreview, empty
                ? "已写入：（空）→ 清空了这一格"
                : "已写入：" + _currentValue);
            lblPreview.ForeColor = empty ? PreviewEmptyColor : PreviewNormalColor;
        }

        /// <summary>过滤关键字变化 → 重建列表。</summary>
        private void TxtFilter_TextChanged(object sender, EventArgs e)
        {
            ApplyFilter(txtFilter.Text);
        }

        /// <summary>
        /// 单击列表里的一项 = 直接把这个部品コード 写进主画面（不用复选框、也不用再点确定）。
        /// 写完把焦点还给输入框，可以接着打字过滤。
        /// </summary>
        private void LstNames_MouseClick(object sender, MouseEventArgs e)
        {
            int index = lstNames.IndexFromPoint(e.Location);

            if (index < 0 || index >= lstNames.Items.Count)
            {
                return;
            }

            lstNames.SelectedIndex = index;
            _activeColumn = index / RowsPerColumn;

            Pick(GetItemValue(lstNames.Items[index]));

            txtFilter.Focus();
            txtFilter.SelectAll();
        }


        /// <summary>
        /// 键盘：<c>1</c>～<c>9</c> / <c>0</c> 按编号写入（始终是本页左列第 1～10 项），
        /// <c>←</c> / <c>→</c> 在两列之间移动选中项，<c>↑</c> / <c>↓</c> 换候选项（到页首 / 页尾再按就翻页），
        /// <c>PageUp</c> / <c>PageDown</c> 翻页，<c>Enter</c> 写入。
        /// 按住 <c>Ctrl</c> 的数字不拦截（想把它当关键字打进输入框时用）。
        /// </summary>
        /// <param name="msg">要处理的 Windows 消息。</param>
        /// <param name="keyData">按键（含修饰键）。</param>
        /// <returns>true = 已经处理掉（不要再交给控件）。</returns>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            bool inPicker = txtFilter.Focused || lstNames.Focused;

            if (!inPicker || (keyData & (Keys.Control | Keys.Alt)) != 0)
            {
                return base.ProcessCmdKey(ref msg, keyData);
            }

            Keys keyCode = keyData & Keys.KeyCode;

            if (keyCode == Keys.Enter)
            {
                Commit();

                return true;
            }

            if (keyCode == Keys.PageUp || keyCode == Keys.PageDown)
            {
                ChangePage(keyCode == Keys.PageDown ? 1 : -1);

                return true;
            }

            if (keyCode == Keys.Left || keyCode == Keys.Right)
            {
                MoveColumn(keyCode == Keys.Right ? 1 : -1);

                return true;
            }

            if (keyCode == Keys.Down || keyCode == Keys.Up)
            {
                MoveSelection(keyCode == Keys.Down ? 1 : -1);

                return true;
            }

            int number = GetNumberKey(keyCode);

            if (number >= 0 && PickByNumber(number))
            {
                return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>把主键（字母区的 <c>D0</c>～<c>D9</c> 和数字小键盘）换成数字；不是数字键时返回 -1。</summary>
        /// <param name="keyCode">按键的主键部分。</param>
        /// <returns>0～9；不是数字键时 -1。</returns>
        private static int GetNumberKey(Keys keyCode)
        {
            if (keyCode >= Keys.D0 && keyCode <= Keys.D9)
            {
                return keyCode - Keys.D0;
            }

            if (keyCode >= Keys.NumPad0 && keyCode <= Keys.NumPad9)
            {
                return keyCode - Keys.NumPad0;
            }

            return -1;
        }

        /// <summary>
        /// 在列表里上下移动选中项（在输入框里按 <c>↑</c> / <c>↓</c> 时用）；
        /// 已经在页首再按 <c>↑</c> → 翻到上一页的最后一项，页尾再按 <c>↓</c> → 翻到下一页的第 1 项。
        /// </summary>
        /// <param name="delta">+1 = 下一项，-1 = 上一项。</param>
        private void MoveSelection(int delta)
        {
            if (lstNames.Items.Count == 0)
            {
                // 这一页没有候选项（过滤后为空）→ 按方向翻页（到头了什么都不做）
                ChangePage(delta);

                return;
            }

            int current = lstNames.SelectedIndex;
            int next = current < 0
                ? (delta > 0 ? 0 : lstNames.Items.Count - 1)
                : current + delta;

            if (next < 0)
            {
                ChangePage(-1);

                return;
            }

            if (next >= lstNames.Items.Count)
            {
                ChangePage(1);

                return;
            }

            lstNames.SelectedIndex = next;
            _activeColumn = next / RowsPerColumn;
            EnsureRowVisible(next);
        }

        /// <summary>
        /// 在双列之间左右移动选中项（<c>←</c> / <c>→</c>）：行号不变，只换列；
        /// 目标列没有这么多种项时落到那一列的最后一项。到了最左 / 最右列时什么都不做。
        /// </summary>
        /// <param name="delta">+1 = 右列，-1 = 左列。</param>
        private void MoveColumn(int delta)
        {
            int targetColumn = SelectedColumn + delta;

            if (targetColumn < 0 || targetColumn >= ColumnCount)
            {
                return;
            }

            int current = lstNames.SelectedIndex;
            int row = current < 0 ? 0 : current % RowsPerColumn;
            int index = (targetColumn * RowsPerColumn) + row;

            if (index >= lstNames.Items.Count)
            {
                index = lstNames.Items.Count - 1;
            }

            if (index < 0)
            {
                return;
            }

            lstNames.SelectedIndex = index;
            _activeColumn = targetColumn;
            EnsureRowVisible(index);
        }

        /// <summary>【关闭】：关掉本窗口（已经写入的值留在主画面的单元格里）。</summary>
        private void BtnClose_Click(object sender, EventArgs e)
        {
            Close();
        }
    }
}

