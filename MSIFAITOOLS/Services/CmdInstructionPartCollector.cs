using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MSIFAITOOLS.Services
{
    /// <summary>
    /// 从一个「アッセンブリ図」出发，顺着要領図清单收集「要領図的部品」的结果。
    /// 由 <see cref="CmdInstructionPartCollector.Collect"/> 生成，供【CMD 分析】入库。
    /// </summary>
    internal sealed class CmdInstructionPartResult
    {
        public CmdInstructionPartResult(string drawingNo)
        {
            DrawingNo = drawingNo ?? string.Empty;
            Parts = new List<PartBasicInfo>();
            Notes = new List<string>();
        }

        /// <summary>アッセンブリ図 の 図番。</summary>
        public string DrawingNo { get; private set; }

        /// <summary>命中的部品明细（尚未入库）。</summary>
        public List<PartBasicInfo> Parts { get; private set; }

        /// <summary>处理过程中的提示（由调用方写进日志）。</summary>
        public List<string> Notes { get; private set; }

        /// <summary><c>01_アッセンブリ図_要領図.csv</c> 里的要領図条数。</summary>
        public int YoryoRowCount { get; set; }

        /// <summary>实际读到的 <c>02_要領図_部品機能情報.csv</c> 个数。</summary>
        public int YoryoPartFileCount { get; set; }

        /// <summary>缺少（01 / 02）文件的个数。</summary>
        public int MissingFileCount { get; set; }

        /// <summary>
        /// 同一要領図 内「品種 + 部品名 + 区分 + 部品コード」全部相同而被丢弃的行数
        /// （区分 或 品種 不同 = 另一条明细，各留一条）。
        /// （品種为空的行<b>不再丢弃</b>，见 <see cref="SharedRowCount"/>。）
        /// </summary>
        public int SkippedRowCount { get; set; }

        /// <summary>
        /// 「品種」为空（含 02 文件没有「品種」列 = 単純部品表 / 普通部品表）的
        /// <b>共通部品</b>登录的条数。
        /// </summary>
        public int SharedRowCount { get; set; }

        /// <summary>
        /// 部品コード 为空 / 无效（「―」「-」等占位符、纯数字、不含英文字母）<b>且部品名也读不出来</b>
        /// 而被丢弃的行数（部品名可读的行照常登录，部品コード 留空，见 <see cref="CmdInstructionPartCollector.NoCodeRemark"/>）。
        /// </summary>
        public int InvalidCodeRowCount { get; set; }
    }

    /// <summary>
    /// 【CMD 分析】的追加步骤：把要領図的部品挂到アッセンブリ図上（<b>不调用 AI</b>、不写任何文件）。
    ///
    /// 流程：
    /// <list type="number">
    ///   <item>输入：一览中分类为「アッセンブリ図」的 PDF，它的「品種」取自
    ///         <c>&lt;输出根目录&gt;\classify\PdfInfoList.txt</c> 的「品種」列
    ///         （老清单没有这一列时退回「分类依据」列）；</item>
    ///   <item>读 <c>&lt;输出根目录&gt;\&lt;図番号&gt;\01_アッセンブリ図_要領図.csv</c>
    ///         （項目 / 要領図漢字 / 図番），取出该装配图引用的全部「要領図」図番；</item>
    ///   <item>按每个要領図図番找到 <c>&lt;输出根目录&gt;\&lt;図番&gt;\02_要領図_部品機能情報.csv</c>
    ///         （品種 / 部品名 / 枠区分 / 部品コード / 員数）—— CadPartSplitter 的文件夹名是
    ///         PDF 文件名，常带分类名（<c>H453U10002要領図</c>），定位规则见 <see cref="LocateOutputFile"/>；</item>
    ///   <item>「品種」出现在装配图的品種里（<see cref="PdfClassification.Kind"/>：清单「品種」列原文，
    ///         老清单没有这一列时为「分类依据」列）的行保留 —— 判定用 <see cref="CmdKindMatcher"/>
    ///         （第 4 步 特注品 同一套）：<b>品種原文里出现过的品種都算命中</b>。原文形如
    ///         <c>H310 １７ラシッサ V引違戸2枚建枠 Wモーション アッセンブリ図</c> 时一起命中
    ///         「V引違戸2枚建」「引違戸2枚建」「引違戸2枚建枠」；<c>H310 V片引戸/2/3枚建/V引分戸枠</c>
    ///         会先按 <c>/</c> 切开，再把「V片引戸」与「2」「3枚建」组合回「V片引戸2枚建」「V片引戸3枚建」。
    ///         唯一的例外是<b>后面紧跟数字的泛称</b>：原文里有「片引戸2枚建」时「片引戸」不算命中
    ///         （<c>H467U10002_V片引戸2枚建</c> 不会把「片引戸」品種的行也吞进来）；</item>
    ///   <item>「品種」<b>为空</b>的行（02 是単純部品表 / 普通部品表，或整张表没有「品種」列）
    ///         代表<b>所有品種共用</b>的部品：<b>不再丢弃</b>，一律登录，备註写 <c>品種：共通</c>；</item>
    ///   <item>部品コード 应该是<b>含英文字母</b>的编码；为空、「―」「-」「／」等占位符、纯数字时
    ///         <b>不再丢弃</b> —— 只要「部品名」是真实部品（含非数字文字），照常登录，
    ///         部品コード 留空、備注追加 <c>部品コード：なし</c>；部品名也读不出来时才跳过；</item>
    ///   <item>命中的行转成 <see cref="PartBasicInfo"/>：図番 = アッセンブリ図 の図番、
    ///         部品図番 = 要領図 の図番、枠区分 / 員数 取 02 文件的同名列（没有「枠区分」列时留空）、
    ///         備注 = <c>品種：xxx</c>（+ 項目；无品種行写 <c>品種：共通</c>）、校验状态 = 未校验；</item>
    ///   <item>部品名的<b>位置前缀</b>：把「項目」的第一项加「部」（<c>A,M</c> → <c>A部</c>），
    ///         到装配图的 <c>parts_info.json</c> 里找这个标记；标记必须出现在<b>不同的零件图</b>
    ///         （json 的 <c>index</c> 不同，同一张图上多次仍算一处），并且这些零件图的<b>全部 text</b>
    ///         整体构成 <c>A ⊆ B</c> / <c>B ⊆ A</c> 的包含关系时才分割；满足时按排列方向
    ///         （左右 / 上下）给部品名加「右 / 左」「上 / 下」——<c>縦枠上部スペーサー</c> 拆成
    ///         <c>右縦枠上部スペーサー</c> + <c>左縦枠上部スペーサー</c>（见 <see cref="PartsInfoIndex"/>）。
    ///         拆出来的每一条备注都追加位置标记 <c>位置：A部 右</c>
    ///         （前缀与阶段 A2 的 <c>位置：④4 右</c> 相同，部品基本信息画面据此把这类行标成淡紫色）。</item>
    ///   <item>「部材名」：同一个标记（<c>A部</c>）所在零件图的<b>全部 text</b>，去掉<b>含数字</b>的文字、
    ///         去掉 <c>XX部</c> 形式的位置标记，剩下的去重后用 <c>|</c> 连接
    ///         （<c>A部</c> → <c>縦枠</c>、<c>B部</c> → <c>鴨居|上レール</c>，
    ///         <see cref="PartsInfoIndex.ResolveMarkMemberName"/>）；找不到标记 / 算不出来时留空，
    ///         写库时由 <see cref="PartBasicInfoRepository"/> 统一填「その他」。</item>
    /// </list>
    ///
    /// 页码固定为 1、番号由调用方给起始值后连续编号（部品基本信息表的唯一索引是
    /// 図番 + 页码 + 番号 + 部品コード），重复执行不会产生重复行。
    ///
    /// 注：装配图<b>自身</b>的部品先由 <see cref="CmdCalloutPartSplitter"/> 按圈号（<c>callouts</c>）分割，
    /// 本步骤只负责追加要領図 的部品，两者互不影响。
    /// </summary>
    internal sealed class CmdInstructionPartCollector
    {
        /// <summary>アッセンブリ図 → 要領図 的对照表文件名（CadPartSplitter 生成）。</summary>
        public const string YoryoListFileName = "01_アッセンブリ図_要領図.csv";

        /// <summary>要領図 的部品明细文件名（CadPartSplitter 生成；旧名 <c>LT_STEP2.csv</c>）。</summary>
        public const string YoryoPartFileName = "02_要領図_部品機能情報.csv";

        /// <summary>改名前的旧文件名：老分解结果里可能还留着它，按新名字取不到时兜底用。</summary>
        public const string LegacyYoryoPartFileName = "LT_STEP2.csv";

        /// <summary>备注里「品種」的前缀。</summary>
        public const string RemarkKindPrefix = "品種：";

        /// <summary>
        /// 没有品種（或 02 文件没有「品種」列）的行算「所有品種共用」的部品，
        /// 备注里写 <c>品種：共通</c>。
        /// </summary>
        public const string SharedKindText = "共通";

        /// <summary>
        /// 02 文件的部品コード 为空 / 占位符（「―」「-」）或纯数字时，部品照常登录，
        /// 备注里用这段文字标注「没有部品コード」。
        /// </summary>
        public const string NoCodeRemark = "部品コード：なし";

        /// <summary>
        /// 共通部品的去重键前缀：以 <c>#</c> 开头，不会和归一化后的品種文字（字母 / 数字 / 汉字）相同，
        /// 因此「同一部品既有品種行又有共通行」时两条都会保留。
        /// </summary>
        private const string SharedDedupeKey = "#共通";

        /// <summary>01_アッセンブリ図_要領図.csv 的列名。</summary>
        private const string HeaderItem = "項目";

        private const string HeaderYoryoName = "要領図漢字";
        private const string HeaderYoryoDrawingNo = "図番";

        /// <summary>02_要領図_部品機能情報.csv 的列名。</summary>
        private const string HeaderKind = "品種";

        private const string HeaderPartName = "部品名";

        /// <summary>
        /// 枠区分 的列名（単純部品表 / 普通部品表转来的 02 有这一列；品種表转来的留空）。
        /// </summary>
        private const string HeaderFrameKind = "枠区分";

        private const string HeaderPartCode = "部品コード";
        private const string HeaderQuantity = "員数";

        /// <summary>位置标记的结尾字（parts_info.json 里写作 <c>A部</c> / <c>F部</c> …）。</summary>
        private const string MarkSuffix = "部";

        /// <summary>没有位置前缀时用「一个空前缀」占位：部品名原样、只生成一条。</summary>
        private static readonly string[] EmptyPrefixes = new string[] { string.Empty };

        /// <summary>分词用的分隔符（半角 / 全角空格、常见中英文标点）。</summary>
        private static readonly char[] WordSeparators = new char[]
        {
            ' ', '\u3000', '\t', '\r', '\n', ',', '、', '，', '/', '／', '・', '|', '｜',
            ':', '：', ';', '；', '(', ')', '（', '）', '「', '」', '【', '】', '［', '］'
        };

        /// <summary>
        /// 读一个要領図 的 <c>02_要領図_部品機能情報.csv</c>，把「品種 ∈ 品種列」的行转成部品基本信息。
        /// 部品コード 为空 / 不含英文字母（<c>―</c>、<c>-</c>、纯数字等占位内容）的行会被丢弃。
        /// 部品名会按 <paramref name="partsInfo"/> 里「項目 + 部」标记的排列加位置前缀（右 / 左、上 / 下）；
        /// 同一个标记还用来算「部材名」（标记所在零件图的 texts，去掉数字 / <c>XX部</c> 后连接）。
        /// </summary>
        private void CollectFromYoryoParts(PdfClassification assembly, string outputDirectory, string yoryoNo,
            string item, string yoryoName, string kindText, int startNumber, HashSet<string> addedKeys,
            PartsInfoIndex partsInfo, CmdInstructionPartResult result)
        {
            string path = LocateOutputFile(outputDirectory, yoryoNo, YoryoPartFileName);

            if (path == null)
            {
                result.MissingFileCount++;
                AddNote(result, string.Format(
                    "  要領図 {0}：缺少 {1}（已按「{0}」「{0}_P*」「{0}*」目录查找{2}）",
                    yoryoNo, YoryoPartFileName, DescribePrefixedFolders(outputDirectory, yoryoNo)));

                return;
            }

            List<string[]> rows;

            try
            {
                rows = ReadCsv(path);
            }
            catch (Exception ex)
            {
                AddNote(result, string.Format("  要領図 {0}：{1} 读取失败（{2}：{3}）", yoryoNo,
                    YoryoPartFileName, ex.GetType().Name, ex.Message));

                return;
            }

            if (rows.Count == 0)
            {
                AddNote(result, string.Format("  要領図 {0}：{1} 为空", yoryoNo, YoryoPartFileName));
                return;
            }

            string[] header = rows[0];
            int kindCol = IndexOfHeader(header, HeaderKind);
            int nameCol = IndexOfHeader(header, HeaderPartName);
            int frameKindCol = IndexOfHeader(header, HeaderFrameKind);
            int codeCol = IndexOfHeader(header, HeaderPartCode);
            int quantityCol = IndexOfHeader(header, HeaderQuantity);

            if (kindCol < 0)
            {
                // 単純部品表 / 普通部品表转来的 02：没有「品種」列 → 全部行按「无品種（共通）」登录
                AddNote(result, string.Format(
                    "  要領図 {0}：表头没有「{1}」列 → 全部行按无品種（共通）登录（表头：{2}）",
                    yoryoNo, HeaderKind, JoinHeader(header)));
            }

            if (nameCol < 0 && codeCol < 0)
            {
                AddNote(result, string.Format("  要領図 {0}：表头没有「部品名 / 部品コード」列，已跳过（表头：{1}）",
                    yoryoNo, JoinHeader(header)));

                return;
            }

            // 有「部品コード」列时才校验编码：没有该列的老格式文件仍按原规则（部品名或部品コード 非空）收集
            bool requireValidCode = codeCol >= 0;

            // 先看这个文件里有哪些品種，再一次性判定「命中装配图品種」的品種集合。
            // 品種为空的行 = 所有品種共用的部品（単純部品表 / 普通部品表），单独计数、不参与品種匹配
            Dictionary<string, string> kindTexts =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int sharedRowTotal = 0;

            for (int rowIndex = 1; rowIndex < rows.Count; rowIndex++)
            {
                string[] row = rows[rowIndex];

                if (IsEmptyRow(row))
                {
                    continue;
                }

                string raw = Cell(row, kindCol).Trim();
                string key = NormalizeKey(raw);

                if (IsBlankKind(key))
                {
                    sharedRowTotal++;

                    continue;
                }

                if (kindTexts.ContainsKey(key))
                {
                    continue;
                }

                kindTexts.Add(key, raw);
            }

            // 品種比对交给公共实现 <see cref="CmdKindMatcher"/>（与第 4 步 特注品 同一套规则）：
            // 品種原文里出现过的品種都算命中（V 前缀 / 枠 后缀可省略、跨分隔符 / 数量组合也能命中），
            // 只有「后面紧跟数字的泛称」（片引戸 と 片引戸2枚建）不算
            HashSet<string> matched = CmdKindMatcher.ResolveMatchedKinds(kindTexts.Keys, kindText);
            List<string> fileRows = new List<string>();

            result.YoryoPartFileCount++;

            if (matched.Count == 0 && sharedRowTotal == 0)
            {
                if (kindTexts.Count == 0)
                {
                    AddNote(result, string.Format("  要領図 {0}：{1} 里没有品種、也没有部品行",
                        yoryoNo, YoryoPartFileName));
                }
                else
                {
                    AddNote(result, string.Format("  要領図 {0}：品種（{1}）都不在品種列里，跳过",
                        yoryoNo, JoinLimited(new List<string>(kindTexts.Values), 4)));
                }

                return;
            }

            if (kindTexts.Count > 0 && matched.Count == 0)
            {
                AddNote(result, string.Format(
                    "  要領図 {0}：品種（{1}）都不在品種列里 → 只登录无品種（共通）的 {2} 行",
                    yoryoNo, JoinLimited(new List<string>(kindTexts.Values), 4), sharedRowTotal));
            }
            else if (sharedRowTotal > 0)
            {
                AddNote(result, string.Format("  要領図 {0}：另有 {1} 行没有品種（共通部品），一并登录",
                    yoryoNo, sharedRowTotal));
            }

            int rowCount = 0;
            int expandedCount = 0;
            int invalidCodeCount = 0;
            int noCodeCount = 0;
            int sharedCount = 0;
            int skippedCount = 0;

            // 「A部」这类位置标记（01 要領図 清单的「項目」第一项 + 「部」）在装配图上的情况：
            //   ① 出现 2 处以上 → 按排列方向给部品名加「右 / 左」「上 / 下」；
            //   ② 同一次查找顺便得出「部材名」：标记所在零件图的全部 texts，
            //      去掉含数字的、去掉 XX部 形式的位置标记，去重后用「|」连接（见 PartsInfoIndex）
            string itemMark = BuildItemMark(item);

            PartMarkSplitPlan splitPlan = partsInfo == null || itemMark.Length == 0
                ? null
                : partsInfo.ResolveSplit(itemMark);

            string memberName = partsInfo == null || itemMark.Length == 0
                ? string.Empty
                : partsInfo.ResolveMarkMemberName(itemMark);

            for (int rowIndex = 1; rowIndex < rows.Count; rowIndex++)
            {
                string[] row = rows[rowIndex];

                if (IsEmptyRow(row))
                {
                    continue;
                }

                string rawKind = Cell(row, kindCol).Trim();
                string kindKey = NormalizeKey(rawKind);

                // 品種为空（或只写了「―」「-」「／」「共通」「なし」等占位符）= 共通部品（不分品種），
                // 一律登录；有品種时必须是命中装配图品種的品種（其余品種的部品不属于这张装配图）
                bool isShared = IsBlankKind(kindKey);

                if (!isShared && !matched.Contains(kindKey))
                {
                    continue;
                }

                string partName = Cell(row, nameCol);
                string partCode = Cell(row, codeCol);
                string frameKind = Cell(row, frameKindCol);

                // 部品コード 应该是「含英文字母」的编码（空 / 「―」「-」/ 纯数字 = 没有可用的编码）。
                // 没有可用编码时**不直接丢弃**：部品名是真实部品（如「ロットＮｏ．ラベル」「ストライク」）
                // 就照常登录，部品コード 留空、备注写「部品コード：なし」；
                // 只有部品名也读不出来（列错位 / 尺寸被当成部品名）时才跳过。
                bool hasValidCode = IsValidPartCode(partCode);

                if (requireValidCode && !hasValidCode)
                {
                    if (!IsUsablePartName(partName))
                    {
                        result.InvalidCodeRowCount++;
                        invalidCodeCount++;

                        continue;
                    }

                    partCode = string.Empty;
                }

                if (!requireValidCode && partName.Length == 0 && partCode.Length == 0)
                {
                    continue;
                }

                // 同一要領図 里同品種 / 同部品 / 同コード / 同区分 只取一次
                //（共通部品用固定键，不与同名同碼的「有品種」行互相吞掉）。
                // 「区分」一定要进键：同一个部品コード 会同时用在不同的区分上
                //（例：LAVS639「ロットＮｏ．ラベル」在 上枠セット / 縦枠セット 各 1 条），
                // 少了区分，第二条会被当成重复丢掉
                string dedupeKey = (isShared ? SharedDedupeKey : kindKey) + "#" +
                    Normalize(partName) + "#" + Normalize(partCode) + "#" + NormalizeKey(frameKind);

                if (!addedKeys.Add(dedupeKey))
                {
                    result.SkippedRowCount++;
                    skippedCount++;

                    continue;
                }

                if (!hasValidCode)
                {
                    // 真正登录的「没有部品コード」行数（被去重丢掉的行不算）
                    noCodeCount++;
                }

                // 部品名的位置前缀：項目（A,M → A）在 parts_info.json 里出现 2 处以上时，
                // 按排列方向拆成「右… / 左…」或「上… / 下…」多条（部品名为空时不加前缀）。
                // 部材名用**同一套**前缀（右縦枠 / 左縦枠），见下面的 PrefixedMemberNameAt
                IList<string> namePrefixes = EmptyPrefixes;

                if (splitPlan != null && splitPlan.ShouldSplit && partName.Length > 0)
                {
                    namePrefixes = splitPlan.Prefixes;
                }

                for (int prefixIndex = 0; prefixIndex < namePrefixes.Count; prefixIndex++)
                {
                    string prefix = namePrefixes[prefixIndex] ?? string.Empty;
                    string displayName = prefix.Length == 0 ? partName : prefix + partName;

                    // 部材名：拆分时取「该条对应零件图」的部材名再加同一个方向前缀（右縦枠 / 左縦枠），
                    // 不拆分时用整行的合并值；为空 / 算不出来（写库补「その他」）时一律不加前缀
                    string rowMemberName = memberName;

                    if (prefix.Length > 0 && splitPlan != null)
                    {
                        rowMemberName = splitPlan.PrefixedMemberNameAt(prefixIndex, memberName);
                    }

                    PartBasicInfo part = new PartBasicInfo(
                        assembly.Stem,
                        1,
                        startNumber + result.Parts.Count,
                        displayName,
                        yoryoNo,
                        frameKind,
                        Cell(row, quantityCol),
                        string.Empty,
                        string.Empty,
                        partCode);

                    part.Remark = BuildRemark(isShared ? SharedKindText : kindTexts[kindKey], item);

                    // 按「項目」的位置拆成多条（部品名加了「右 / 左」「上 / 下」）时，备注里留下
                    // 与第 2 步按圈号分割**同一个前缀**的位置标记（例：位置：A部 右）——
                    // 部品基本信息画面据此把这类行也标成淡紫色（PartBasicInfoForm.IsSplitRow）
                    if (prefix.Length > 0)
                    {
                        string position = CmdCalloutPartSplitter.RemarkPositionPrefix +
                            (itemMark ?? string.Empty) + " " + prefix;

                        part.Remark = string.IsNullOrEmpty(part.Remark)
                            ? position
                            : part.Remark + "；" + position;
                    }

                    // 02 里没有部品コード 的部品（ロットＮｏ．ラベル / ストライク …）也照常登录，
                    // 备注里标注清楚，方便和「有部品コード」的部品区分开
                    if (!hasValidCode)
                    {
                        part.Remark = string.IsNullOrEmpty(part.Remark)
                            ? NoCodeRemark
                            : part.Remark + "；" + NoCodeRemark;
                    }

                    part.SourceKind = PartSourceKind.CmdYoryo;
                    part.SourceTag = PartSourceTag.CmdYoryo;
                    part.SourceFile = path;
                    part.PdfFile = assembly.FilePath ?? string.Empty;
                    part.VerifyStatus = PartVerifyStatus.NotChecked;

                    // 算不出来时留空，写库时由 PartBasicInfoRepository 统一填「その他」。
                    // 部材名置换在这里（赋予 MemberName 时）做一次：connJP1 / T_M_MergeName 的
                    // MsifDevName（图面上的词）→ GenpinName（要登录的词），位置前缀已先拼好
                    //（右鴨居 → 右上枠），库里存置换后的值，读回时不再置换。
                    part.MemberName = rowMemberName;

                    result.Parts.Add(part);
                }

                rowCount++;

                if (isShared)
                {
                    sharedCount++;
                    result.SharedRowCount++;
                }
                else if (!fileRows.Contains(kindTexts[kindKey]))
                {
                    fileRows.Add(kindTexts[kindKey]);
                }

                expandedCount += namePrefixes.Count;
            }

            string countText = (rowCount - sharedCount) + " 行";

            if (sharedCount > 0)
            {
                countText += " + 无品種（共通）" + sharedCount + " 行";
            }

            AddNote(result, string.Format("  要領図 {0}（{1}）：品種命中 {2} / 命中品種 {3}",
                yoryoNo, Shorten(yoryoName, 18), countText, JoinLimited(fileRows, 4)));

            if (noCodeCount > 0)
            {
                AddNote(result, string.Format(
                    "  要領図 {0}：部品コード 为空 / 无效 {1} 条 → 按部品名登录（部品コード 留空，备注「{2}」）",
                    yoryoNo, noCodeCount, NoCodeRemark));
            }

            if (invalidCodeCount > 0)
            {
                AddNote(result, string.Format(
                    "  要領図 {0}：部品コード 为空 / 无效、部品名也读不出来 {1} 条，已跳过",
                    yoryoNo, invalidCodeCount));
            }

            if (skippedCount > 0)
            {
                // 去重是「整行相同」才算重复（区分 / 品種 不同会各留一条），
                // 被丢掉的行数写进日志，避免「明明有两条、画面只剩一条」查不出来
                AddNote(result, string.Format(
                    "  要領図 {0}：同一「品種 + 部品名 + 区分 + 部品コード」重复 {1} 行，已去重（区分 / 品種 不同会各留一条）",
                    yoryoNo, skippedCount));
            }

            if (rowCount > 0 && memberName.Length > 0)
            {
                AddNote(result, string.Format(
                    "  要領図 {0}：部材名「{1}」按「項目 {2} → {3} 零件图 texts（去掉数字 / {4}）」取得",
                    yoryoNo, memberName, itemMark, PartsInfoIndex.FileName, MarkSuffix));
            }
            else if (rowCount > 0 && itemMark.Length > 0 && partsInfo != null)
            {
                AddNote(result, string.Format(
                    "  要領図 {0}：{1} 里没有 {2}（或过滤后不剩文字）→ 部材名写「{3}」",
                    yoryoNo, PartsInfoIndex.FileName, itemMark, PartBasicInfo.MemberNameFallback));
            }

            if (splitPlan != null && expandedCount > rowCount)
            {
                // 部材名也按同一套位置前缀：拆分时一并提示「右縦枠 / 左縦枠」，便于核对
                string memberNote = splitPlan.HasMemberNames && memberName.Length > 0
                    ? "；部材名 " + splitPlan.JoinMemberNamesWithPrefix()
                    : string.Empty;

                AddNote(result, string.Format(
                    "  要領図 {0}：{1} 在 {2} 中 {3} 个零件图里出现、{4}排列 → 部品名加「{5}」（{6} 行 → {7} 条）{8}",
                    yoryoNo, splitPlan.MarkText, PartsInfoIndex.FileName, splitPlan.PointCount,
                    splitPlan.LayoutText, splitPlan.JoinPrefixes(), rowCount, expandedCount, memberNote));
            }
            else if (splitPlan != null && splitPlan.PointCount > 1)
            {
                // 出现在多个零件图里却没分割：文字互不包含（不是同一部品的不同位置）/ 超过 3 个零件图
                AddNote(result, string.Format(
                    "  要領図 {0}：{1} 在 {2} 中 {3} 个零件图里出现，但{4} → 部品名不加位置前缀",
                    yoryoNo, splitPlan.MarkText, PartsInfoIndex.FileName, splitPlan.PointCount,
                    splitPlan.BlockReason.Length == 0 ? "部品名为空" : splitPlan.BlockReason));
            }
        }

        /// <summary>
        /// 收集该アッセンブリ図 名下、品種命中的要領図部品。
        /// </summary>
        /// <param name="assembly">
        /// 一览中的アッセンブリ図（<see cref="PdfClassification.Kind"/> 即清单「品種」列原文；
        /// 有这一列但格为空 = 没有品種，只登录共通部品行；只有老清单没有这一列时它等于分类依据）。
        /// </param>
        /// <param name="outputDirectory">分解输出根目录（&lt;PDF 文件夹&gt;\AiAppData）。</param>
        /// <param name="startNumber">本次追加行的起始「番号」（接在已有行之后）。</param>
        public CmdInstructionPartResult Collect(PdfClassification assembly, string outputDirectory,
            int startNumber)
        {
            if (assembly == null)
            {
                throw new ArgumentNullException(nameof(assembly));
            }

            string drawingNo = assembly.Stem;
            CmdInstructionPartResult result = new CmdInstructionPartResult(drawingNo);
            string kindText = assembly.Kind ?? string.Empty;

            // 品種只来自 PdfInfoList.txt 的「品種」列（不再从「分类依据」列推断）：
            // 该列为空 = 没有品種，下面只会登录「品種为空（共通）」的部品行
            if (kindText.Trim().Length == 0)
            {
                AddNote(result, string.Format(
                    "{0} 里这张图的「品種」列为空 → 只登录无品種（共通）的部品行（要按品種筛选请在上游清单的「品種」列补值）",
                    PdfClassifier.PdfInfoListFileName));
            }

            string yoryoPath = LocateOutputFile(outputDirectory, drawingNo, YoryoListFileName);

            if (yoryoPath == null)
            {
                result.MissingFileCount++;

                AddNote(result, string.Format("缺少 {0}（{1}）：跳过要領図部品",
                    YoryoListFileName, Path.Combine(outputDirectory ?? string.Empty, drawingNo)));

                return result;
            }

            List<string[]> yoryoRows;

            try
            {
                yoryoRows = ReadCsv(yoryoPath);
            }
            catch (Exception ex)
            {
                AddNote(result, string.Format("{0}：读取失败（{1}：{2}）", YoryoListFileName,
                    ex.GetType().Name, ex.Message));

                return result;
            }

            if (yoryoRows.Count == 0)
            {
                AddNote(result, YoryoListFileName + "：文件为空");
                return result;
            }

            string[] yoryoHeader = yoryoRows[0];
            int drawingNoCol = IndexOfHeader(yoryoHeader, HeaderYoryoDrawingNo);
            int yoryoNameCol = IndexOfHeader(yoryoHeader, HeaderYoryoName);
            int itemCol = IndexOfHeader(yoryoHeader, HeaderItem);

            if (drawingNoCol < 0)
            {
                AddNote(result, YoryoListFileName + "：表头没有「" + HeaderYoryoDrawingNo +
                    "」列（表头：" + JoinHeader(yoryoHeader) + "）");

                return result;
            }

            // 要領図 図番 → 項目 / 要領図漢字（同一図番出现多次时合并項目）
            List<string> yoryoOrder = new List<string>();
            Dictionary<string, string> items = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            for (int rowIndex = 1; rowIndex < yoryoRows.Count; rowIndex++)
            {
                string[] row = yoryoRows[rowIndex];

                if (IsEmptyRow(row))
                {
                    continue;
                }

                string yoryoNo = CleanDrawingNo(Cell(row, drawingNoCol));

                if (yoryoNo.Length == 0)
                {
                    continue;
                }

                result.YoryoRowCount++;

                if (!items.ContainsKey(yoryoNo))
                {
                    yoryoOrder.Add(yoryoNo);
                    items.Add(yoryoNo, Cell(row, itemCol));
                    names.Add(yoryoNo, Cell(row, yoryoNameCol));
                }
                else
                {
                    // 同一要領図 在多个「項目」下出现：項目合并显示（A,M / B / F …）
                    string extra = Cell(row, itemCol);

                    if (extra.Length > 0 && items[yoryoNo].IndexOf(extra, StringComparison.Ordinal) < 0)
                    {
                        items[yoryoNo] = items[yoryoNo].Length == 0
                            ? extra
                            : items[yoryoNo] + " / " + extra;
                    }
                }
            }

            if (yoryoOrder.Count == 0)
            {
                AddNote(result, YoryoListFileName + "：没有读到要領図図番");
                return result;
            }

            AddNote(result, string.Format("{0}：{1} 行 → 要領図 {2} 个（{3}）",
                YoryoListFileName, result.YoryoRowCount, yoryoOrder.Count,
                JoinLimited(yoryoOrder, 6)));

            HashSet<string> addedKeys = new HashSet<string>(StringComparer.Ordinal);

            // 位置标记（A部 / B部 …）索引：装配图文件夹里的 parts_info.json，用来给部品名加「右 / 左」「上 / 下」
            PartsInfoIndex partsInfo = LoadPartsInfo(outputDirectory, drawingNo, result);

            foreach (string yoryoNo in yoryoOrder)
            {
                CollectFromYoryoParts(assembly, outputDirectory, yoryoNo, items[yoryoNo], names[yoryoNo],
                    kindText, startNumber, addedKeys, partsInfo, result);
            }

            return result;
        }

        /// <summary>
        /// 读取装配图的 <c>parts_info.json</c>（多页 PDF 时取第一个存在的页目录）。
        /// 文件不存在时返回 null（不给部品名加前缀，保持老行为）；解析失败时记一条提示后返回 null。
        /// </summary>
        private static PartsInfoIndex LoadPartsInfo(string outputDirectory, string drawingNo,
            CmdInstructionPartResult result)
        {
            string path = LocateOutputFile(outputDirectory, drawingNo, PartsInfoIndex.FileName);

            if (path == null)
            {
                return null;
            }

            PartsInfoIndex index = PartsInfoIndex.Load(path);

            if (index == null)
            {
                return null;
            }

            if (!string.IsNullOrEmpty(index.LoadError))
            {
                AddNote(result, string.Format("{0}：{1} → 部品名不按位置分割",
                    PartsInfoIndex.FileName, index.LoadError));

                return null;
            }

            return index;
        }

        /// <summary>
        /// 把 01 的「項目」变成 <c>parts_info.json</c> 里的位置标记文字：
        /// 按逗号等分隔符取<b>第一项</b>，再补「部」字 —— <c>A,M</c> → <c>A</c> → <c>A部</c>。
        /// 为空返回空串；已经以「部」结尾时原样返回。
        /// </summary>
        private static string BuildItemMark(string item)
        {
            string text = (item ?? string.Empty).Trim();

            if (text.Length == 0)
            {
                return string.Empty;
            }

            string first = string.Empty;
            string[] parts = text.Split(WordSeparators, StringSplitOptions.RemoveEmptyEntries);

            foreach (string part in parts)
            {
                string token = part.Trim();

                if (token.Length > 0)
                {
                    first = token;

                    break;
                }
            }

            if (first.Length == 0)
            {
                return string.Empty;
            }

            return first.EndsWith(MarkSuffix, StringComparison.Ordinal) ? first : first + MarkSuffix;
        }

        // ── 归一化 ───────────────────────────────────────────────────────────

        /// <summary>
        /// 匹配用的归一化：全角 ASCII（含全角数字 / 字母 / 括弧）转半角，去掉空白，便于与清单原文比较。
        /// 与 <see cref="CmdKindMatcher.NormalizeKey"/> 同一套规则。
        /// </summary>
        private static string NormalizeKey(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            StringBuilder builder = new StringBuilder(value.Length);

            foreach (char ch in value)
            {
                char current = ch;

                if (ch >= '\uFF01' && ch <= '\uFF5E')
                {
                    current = (char)(ch - 0xFEE0);
                }
                else if (ch == '\u3000')
                {
                    current = ' ';
                }

                if (current == ' ' || current == '\t' || current == '\r' || current == '\n')
                {
                    continue;
                }

                builder.Append(current);
            }

            return builder.ToString().ToUpperInvariant();
        }

        /// <summary>
        /// 「品種」格子为空、或只写了占位内容（<c>―</c> / <c>-</c> / <c>／</c> / <c>・</c> /
        /// <c>共 通</c> / <c>なし</c> / <c>無</c> …）= 没有品種，按<b>共通部品</b>处理。
        /// </summary>
        /// <param name="kindKey">已归一化的品種文字（见 <see cref="NormalizeKey"/>）。</param>
        private static bool IsBlankKind(string kindKey)
        {
            if (string.IsNullOrEmpty(kindKey))
            {
                return true;
            }

            if (string.Equals(kindKey, SharedKindText, StringComparison.Ordinal) ||
                string.Equals(kindKey, "なし", StringComparison.Ordinal) ||
                string.Equals(kindKey, "ナシ", StringComparison.Ordinal) ||
                string.Equals(kindKey, "無", StringComparison.Ordinal))
            {
                return true;
            }

            // 只有破折号 / 斜线 / 中点 / 波浪线之类的占位符也算「没有品種」
            foreach (char ch in kindKey)
            {
                if (ch == '-' || ch == '\u2015' || ch == '\u2014' || ch == '/' ||
                    ch == '\u30FB' || ch == '~' || ch == '*' || ch == '_' || ch == '.')
                {
                    continue;
                }

                return false;
            }

            return true;
        }

        /// <summary>
        /// 部品コード 是否有效：去掉空白、全角转半角并大写后，必须至少含一个英文字母（A-Z）。
        /// 因此「空」「―」「-」「/」「・」等占位符、纯数字（尺寸 / 员数被误填）都判为无效。
        /// </summary>
        private static bool IsValidPartCode(string value)
        {
            string key = NormalizeKey(value);

            if (key.Length == 0)
            {
                return false;
            }

            foreach (char ch in key)
            {
                if (ch >= 'A' && ch <= 'Z')
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 部品名是否像真实部品名：归一化（全角转半角、去空白、大写）后，
        /// 至少有一个「不是数字、也不是占位符号」的字符。
        /// 用于「部品コード 为空」的判断：<c>ロットＮｏ．ラベル</c> / <c>ストライク</c> 算真实部品；
        /// 空串、<c>―</c>、<c>-</c>、<c>／</c>、纯数字（尺寸 / 员数被误读成部品名）不算。
        /// </summary>
        private static bool IsUsablePartName(string value)
        {
            string key = NormalizeKey(value);

            if (key.Length == 0)
            {
                return false;
            }

            foreach (char ch in key)
            {
                if ((ch >= '0' && ch <= '9') ||
                    ch == '-' || ch == '\u2015' || ch == '\u2014' || ch == '/' ||
                    ch == '\u30FB' || ch == '~' || ch == '*' || ch == '_' || ch == '.' ||
                    ch == '(' || ch == ')')
                {
                    continue;
                }

                return true;
            }

            return false;
        }

        /// <summary>把清单里的図番整理成文件夹名（去掉可能的「.pdf」与路径）。</summary>
        private static string CleanDrawingNo(string value)
        {
            string text = (value ?? string.Empty).Trim();

            if (text.Length == 0)
            {
                return string.Empty;
            }

            if (text.IndexOf('\\') >= 0 || text.IndexOf('/') >= 0)
            {
                text = Path.GetFileName(text);
            }

            if (text.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                text = text.Substring(0, text.Length - 4);
            }

            return text.Trim();
        }

        /// <summary>备注文本：<c>品種：片引戸；項目：A,M</c>。</summary>
        private static string BuildRemark(string kindText, string item)
        {
            string remark = RemarkKindPrefix + (kindText ?? string.Empty).Trim();

            string itemText = (item ?? string.Empty).Trim();

            if (itemText.Length > 0)
            {
                remark += "；項目：" + itemText;
            }

            return remark;
        }

        // ── 文件定位 ─────────────────────────────────────────────────────────

        /// <summary>
        /// 在输出根目录下找 <c>&lt;図番&gt;\&lt;fileName&gt;</c>；没有再找
        /// <c>&lt;図番&gt;_P2\&lt;fileName&gt;</c>（多页 PDF 的第 2 页起）等分页目录；
        /// 最后再按「目录名以図番开头、図番后面不是半角字母 / 数字」找 ——
        /// CadPartSplitter 的输出文件夹名是 PDF 文件名（<c>H453U10002要領図</c>），
        /// 而 01 CSV 的「図番」列只有 <c>H453U10002</c>，精确拼路径会找不到。
        /// 改名前的旧名字（<see cref="LegacyYoryoPartFileName"/> 等）也认。都找不到返回 null。
        /// </summary>
        public static string LocateOutputFile(string outputDirectory, string drawingNo, string fileName)
        {
            if (string.IsNullOrWhiteSpace(outputDirectory) || string.IsNullOrWhiteSpace(drawingNo) ||
                string.IsNullOrWhiteSpace(fileName) || !Directory.Exists(outputDirectory))
            {
                return null;
            }

            string stem = drawingNo.Trim();
            string direct = FindInFolder(Path.Combine(outputDirectory, stem), fileName);

            if (direct != null)
            {
                return direct;
            }

            string[] folders;

            try
            {
                folders = Directory.GetDirectories(outputDirectory, stem + "_P*");
            }
            catch (IOException)
            {
                // 枚举分页目录失败不影响后面的「図番 + 分类名」前缀查找
                folders = new string[0];
            }
            catch (UnauthorizedAccessException)
            {
                folders = new string[0];
            }

            List<string> ordered = new List<string>(folders);
            ordered.Sort(StringComparer.OrdinalIgnoreCase);

            foreach (string folder in ordered)
            {
                string path = FindInFolder(folder, fileName);

                if (path != null)
                {
                    return path;
                }
            }

            // ③ 目录名是 PDF 文件名（図番 + 「要領図 / アッセンブリ図」等分类名）时，按图番前缀找。
            //    例：01 CSV 的図番 = H453U10002 → 目录 H453U10002要領図（多页时还有 ..._P2）。
            return FindInPrefixedFolder(outputDirectory, stem, fileName);
        }

        /// <summary>
        /// 在 <paramref name="outputDirectory"/> 下找「目录名以 <paramref name="stem"/> 开头、
        /// 且紧跟其后的字符不是半角字母 / 数字」的文件夹，并在其中找 <paramref name="fileName"/>。
        ///
        /// CadPartSplitter 用 PDF 文件名（不含扩展名）做输出文件夹名，所以会在図番后面带上
        /// 「要領図 / アッセンブリ図」等分类名（<c>H453U10002</c> → <c>H453U10002要領図</c>）。
        /// 排除「后面还跟着半角字母 / 数字」的目录，避免 H453U10002 误配到 H453U100021。
        /// 多个候选目录时按名称排序逐个试，只认真正含有该文件的目录。
        /// </summary>
        private static string FindInPrefixedFolder(string outputDirectory, string stem, string fileName)
        {
            List<string> candidates = FindPrefixedFolders(outputDirectory, stem);

            foreach (string folder in candidates)
            {
                string path = FindInFolder(folder, fileName);

                if (path != null)
                {
                    return path;
                }
            }

            return null;
        }

        /// <summary>
        /// 输出根目录下「目录名以 <paramref name="stem"/> 开头、紧跟其后的字符不是半角字母 / 数字」的
        /// 文件夹（按名称排序）。CadPartSplitter 用 PDF 文件名（不含扩展名）做输出文件夹名，
        /// 所以会在図番后面带上「要領図 / アッセンブリ図」等分类名，多页 PDF 还会带 <c>_P2</c>。
        /// </summary>
        private static List<string> FindPrefixedFolders(string outputDirectory, string stem)
        {
            List<string> candidates = new List<string>();

            if (string.IsNullOrEmpty(stem) || !Directory.Exists(outputDirectory))
            {
                return candidates;
            }

            string[] folders;

            try
            {
                folders = Directory.GetDirectories(outputDirectory);
            }
            catch (IOException)
            {
                return candidates;
            }
            catch (UnauthorizedAccessException)
            {
                return candidates;
            }

            foreach (string folder in folders)
            {
                string name = Path.GetFileName(folder);

                if (name.Length <= stem.Length ||
                    !name.StartsWith(stem, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // 図番后面应接「要領図」「アッセンブリ図」或 _ / - / . / 空格；
                // 若还是半角字母 / 数字，说明是另一个更长的図番（如 H453U100021），不能算命中。
                if (IsAsciiLetterOrDigit(name[stem.Length]))
                {
                    continue;
                }

                candidates.Add(folder);
            }

            candidates.Sort(StringComparer.OrdinalIgnoreCase);

            return candidates;
        }

        /// <summary>
        /// 「缺少 02」时补充说明查找范围：输出目录里和图番前缀匹配的文件夹名；
        /// 一个都没有时提示该 PDF 可能还没分解，便于区分「路径拼错」和「文件真的没生成」。
        /// </summary>
        private static string DescribePrefixedFolders(string outputDirectory, string stem)
        {
            List<string> folders = FindPrefixedFolders(outputDirectory, stem);

            if (folders.Count == 0)
            {
                return "；输出目录里没有「" + stem + "*」文件夹（该 PDF 可能还没执行【开始分解】）";
            }

            List<string> names = new List<string>();

            foreach (string folder in folders)
            {
                names.Add(Path.GetFileName(folder));
            }

            return "；输出目录里匹配的文件夹：" + string.Join(" / ", names.ToArray());
        }

        /// <summary>半角字母 / 数字（判断図番后面是否还连着図番本身）。</summary>
        private static bool IsAsciiLetterOrDigit(char value)
        {
            return (value >= '0' && value <= '9') ||
                   (value >= 'A' && value <= 'Z') ||
                   (value >= 'a' && value <= 'z');
        }

        /// <summary>在 <paramref name="folder"/> 里找 <paramref name="fileName"/>；找不到时再试改名前的旧名字。</summary>
        private static string FindInFolder(string folder, string fileName)
        {
            if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(fileName) || !Directory.Exists(folder))
            {
                return null;
            }

            string path = Path.Combine(folder, fileName);

            if (File.Exists(path))
            {
                return path;
            }

            if (string.Equals(fileName, YoryoPartFileName, StringComparison.OrdinalIgnoreCase))
            {
                path = Path.Combine(folder, LegacyYoryoPartFileName);

                if (File.Exists(path))
                {
                    return path;
                }
            }

            return null;
        }

        /// <summary>该路径是否是要領図 的部品明细文件（<c>02_要領図_部品機能情報.csv</c> 或旧名 <c>LT_STEP2.csv</c>）。</summary>
        public static bool IsYoryoPartFile(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            return path.EndsWith(YoryoPartFileName, StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(LegacyYoryoPartFileName, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 找出一张要領図 PDF 自己的全部 <c>02_要領図_部品機能情報.csv</c>（按页码升序）。
        /// <para>
        /// CadPartSplitter 的输出文件夹名是 PDF 文件名（<c>H453U10002要領図</c>），
        /// 而 PDF 的図番只有 <c>H453U10002</c>，所以不能直接拼 <c>&lt;図番&gt;\02_…</c>：
        /// 这里先看精确目录，再按「目录名以図番开头、后面不是半角字母 / 数字」找
        /// （<see cref="FindPrefixedFolders"/>），并按下划线 + P + 数字解析页码
        /// （<c>H453U10002要領図_P2</c> = 第 2 页）。
        /// <b>同一页只取一个来源</b>：精确目录优先，避免旧分解结果和新分解结果同时存在时，
        /// 同一页的 02 CSV 被读两次而在「页码 + 番号 + 部品コード」上产生重复行。
        /// </para>
        /// <para>
        /// 返回的 <see cref="CmdPartSource.ScanHeader"/> = <c>false</c>（02 文件第 1 行就是表头），
        /// 由 <see cref="CmdPartAnalyzer.Analyze"/> 按列名映射成部品明细。
        /// </para>
        /// </summary>
        /// <param name="outputDirectory">分解输出根目录（&lt;PDF 文件夹&gt;\AiAppData）。</param>
        /// <param name="drawingNo">要領図 的図番（PDF 文件名去扩展名）。</param>
        public static List<CmdPartSource> LocateYoryoPartSources(string outputDirectory, string drawingNo)
        {
            List<CmdPartSource> sources = new List<CmdPartSource>();

            if (string.IsNullOrWhiteSpace(outputDirectory) || string.IsNullOrWhiteSpace(drawingNo) ||
                !Directory.Exists(outputDirectory))
            {
                return sources;
            }

            string stem = drawingNo.Trim();
            HashSet<string> seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<int> seenPages = new HashSet<int>();
            List<string> folders = new List<string>();

            // ① 精确目录：<输出根目录>\<図番>
            string exactFolder = Path.Combine(outputDirectory, stem);

            if (Directory.Exists(exactFolder))
            {
                folders.Add(exactFolder);
            }

            // ② 以図番开头的目录：H453U10002要領図 / H453U10002要領図_P2 / H453U10002_P2 …
            folders.AddRange(FindPrefixedFolders(outputDirectory, stem));

            foreach (string folder in folders)
            {
                string path = FindInFolder(folder, YoryoPartFileName);

                if (path == null || !seenPaths.Add(path))
                {
                    continue;
                }

                int page = ParsePageSuffix(Path.GetFileName(folder), stem);

                // 同一页只取一个来源：精确目录（<図番>）先加入，其次才是带分类名的目录
                // （<図番>要領図 / <図番>要領図_P2）。旧分解结果和新分解结果同时存在时，
                // 两种目录都会有同一页的 02 CSV —— 全部收进来会在同一「页码 + 番号 + 部品コード」
                // 上产生重复行（写库时被唯一索引覆盖 / 拒绝）。
                if (page > 0 && !seenPages.Add(page))
                {
                    continue;
                }

                sources.Add(new CmdPartSource(path, page));
            }

            sources.Sort(delegate(CmdPartSource left, CmdPartSource right)
            {
                int pageCompare = left.Page.CompareTo(right.Page);

                return pageCompare != 0
                    ? pageCompare
                    : string.Compare(left.FilePath, right.FilePath, StringComparison.OrdinalIgnoreCase);
            });

            return sources;
        }

        /// <summary>
        /// 找指定页码目录里的文件（<c>&lt;図番&gt;_P2\parts_info.json</c> 等）：
        /// 先看精确目录，再按 <see cref="FindPrefixedFolders"/> 找带分类名的页目录
        /// （<c>H453U10002要領図_P2</c>）。<paramref name="page"/> ≤ 1 时按第 1 页处理
        /// （见 <see cref="LocateOutputFile"/>）。找不到返回 <c>null</c>。
        /// </summary>
        public static string LocatePageOutputFile(string outputDirectory, string drawingNo, int page,
            string fileName)
        {
            if (page <= 1)
            {
                return LocateOutputFile(outputDirectory, drawingNo, fileName);
            }

            if (string.IsNullOrWhiteSpace(outputDirectory) || string.IsNullOrWhiteSpace(drawingNo) ||
                string.IsNullOrWhiteSpace(fileName) || !Directory.Exists(outputDirectory))
            {
                return null;
            }

            string stem = drawingNo.Trim();
            string pageFolderName = stem + "_P" + page.ToString();

            // ① 精确的页目录：<输出根目录>\<図番>_P2
            string direct = FindInFolder(Path.Combine(outputDirectory, pageFolderName), fileName);

            if (direct != null)
            {
                return direct;
            }

            // ② 带分类名的页目录：<输出根目录>\<図番>要領図_P2
            foreach (string folder in FindPrefixedFolders(outputDirectory, stem))
            {
                if (ParsePageSuffix(Path.GetFileName(folder), stem) != page)
                {
                    continue;
                }

                string path = FindInFolder(folder, fileName);

                if (path != null)
                {
                    return path;
                }
            }

            return null;
        }

        /// <summary>
        /// 从目录名解析页码：<c>&lt;図番&gt;</c> / <c>&lt;図番&gt;要領図</c> = 第 1 页，
        /// <c>…_P2</c> = 第 2 页。<paramref name="folderName"/> 不以 <paramref name="drawingNo"/> 开头时返回 0。
        /// </summary>
        private static int ParsePageSuffix(string folderName, string drawingNo)
        {
            if (string.IsNullOrWhiteSpace(folderName) || string.IsNullOrWhiteSpace(drawingNo))
            {
                return 0;
            }

            string name = folderName.Trim();
            string stem = drawingNo.Trim();

            if (!name.StartsWith(stem, StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            int index = name.LastIndexOf("_P", StringComparison.OrdinalIgnoreCase);

            if (index < 0)
            {
                return 1;
            }

            int page;

            return int.TryParse(name.Substring(index + 2), out page) && page > 1 ? page : 1;
        }

        // ── CSV 读取（RFC 4180，与 CadPartSplitter 的 CsvFile 一致） ─────────

        /// <summary>
        /// 读取 CSV：逗号分隔、双引号包裹的字段内可含逗号 / 换行、内部引号用两个引号转义；
        /// BOM 由 <see cref="File.ReadAllText(string, Encoding)"/> 自动丢弃。
        /// </summary>
        private static List<string[]> ReadCsv(string path)
        {
            List<string[]> rows = new List<string[]>();
            string text = File.ReadAllText(path, Encoding.UTF8);

            if (text.Length == 0)
            {
                return rows;
            }

            List<string> row = new List<string>();
            StringBuilder field = new StringBuilder();
            bool inQuotes = false;
            int i = 0;

            while (i < text.Length)
            {
                char ch = text[i];

                if (inQuotes)
                {
                    if (ch == '\"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '\"')
                        {
                            field.Append('\"');
                            i += 2;

                            continue;
                        }

                        inQuotes = false;
                        i++;

                        continue;
                    }

                    field.Append(ch);
                    i++;

                    continue;
                }

                switch (ch)
                {
                    case '\"':
                        inQuotes = true;
                        i++;
                        break;

                    case ',':
                        row.Add(field.ToString());
                        field.Length = 0;
                        i++;
                        break;

                    case '\r':
                        i++;
                        break;

                    case '\n':
                        row.Add(field.ToString());
                        field.Length = 0;
                        rows.Add(row.ToArray());
                        row.Clear();
                        i++;
                        break;

                    default:
                        field.Append(ch);
                        i++;
                        break;
                }
            }

            if (field.Length > 0 || row.Count > 0)
            {
                row.Add(field.ToString());
                rows.Add(row.ToArray());
            }

            return rows;
        }

        // ── 小工具 ───────────────────────────────────────────────────────────

        /// <summary>取指定列的文本（列号为 -1 或越界时返回空字符串），去掉首尾空白。</summary>
        private static string Cell(string[] row, int column)
        {
            if (row == null || column < 0 || column >= row.Length)
            {
                return string.Empty;
            }

            return (row[column] ?? string.Empty).Trim();
        }

        /// <summary>先按完全一致、再按「包含」找表头列，找不到返回 -1。</summary>
        private static int IndexOfHeader(string[] header, string name)
        {
            if (header == null || string.IsNullOrEmpty(name))
            {
                return -1;
            }

            for (int index = 0; index < header.Length; index++)
            {
                if (string.Equals(Normalize(header[index]), name, StringComparison.Ordinal))
                {
                    return index;
                }
            }

            for (int index = 0; index < header.Length; index++)
            {
                if (Normalize(header[index]).IndexOf(name, StringComparison.Ordinal) >= 0)
                {
                    return index;
                }
            }

            return -1;
        }

        /// <summary>整行都是空白（尾部空行、合并单元格造成的空行）。</summary>
        private static bool IsEmptyRow(string[] row)
        {
            if (row == null)
            {
                return true;
            }

            foreach (string cell in row)
            {
                if (Normalize(cell).Length > 0)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>归一化：去掉半角 / 全角空格与换行（PDF 表头常被拆成两行）。</summary>
        private static string Normalize(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value.Replace(" ", string.Empty)
                        .Replace("\u3000", string.Empty)
                        .Replace("\r", string.Empty)
                        .Replace("\n", string.Empty)
                        .Trim();
        }

        /// <summary>把表头拼成一行，便于在日志里看清「为什么没匹配上」。</summary>
        private static string JoinHeader(string[] header)
        {
            if (header == null || header.Length == 0)
            {
                return "（空）";
            }

            List<string> cells = new List<string>();

            foreach (string cell in header)
            {
                string text = Normalize(cell);
                cells.Add(text.Length == 0 ? "''" : text);
            }

            return string.Join(" | ", cells.ToArray());
        }

        /// <summary>用「/」连接前 <paramref name="max"/> 项，超出部分用「…」表示。</summary>
        private static string JoinLimited(IList<string> values, int max)
        {
            if (values == null || values.Count == 0)
            {
                return "（无）";
            }

            List<string> shown = new List<string>();

            for (int index = 0; index < values.Count && index < max; index++)
            {
                shown.Add(values[index]);
            }

            string text = string.Join(" / ", shown.ToArray());

            return values.Count > max ? text + " …" : text;
        }

        /// <summary>截断过长文本（日志里显示要領図名称用）。</summary>
        private static string Shorten(string value, int max)
        {
            string text = (value ?? string.Empty).Trim();

            if (max <= 0 || text.Length <= max)
            {
                return text.Length == 0 ? "（无名称）" : text;
            }

            return text.Substring(0, max) + "…";
        }

        /// <summary>往结果里追加一条提示。</summary>
        private static void AddNote(CmdInstructionPartResult result, string note)
        {
            if (result != null && !string.IsNullOrEmpty(note))
            {
                result.Notes.Add(note);
            }
        }
    }
}



