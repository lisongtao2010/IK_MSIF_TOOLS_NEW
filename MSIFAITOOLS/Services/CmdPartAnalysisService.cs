using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MSIFAITOOLS.Services
{
    /// <summary>
    /// 【CMD 分析】编排服务：遍历一览中分类为「アッセンブリ図」/「基本図」/「要領図」的 PDF，
    /// 读取 CadPartSplitter 生成的部品表（<b>不调用 AI</b>），
    /// 用 <c>xy.txt</c> 校验后登录到与【AI 分析】完全相同的 SQLite 表
    /// （<see cref="PartBasicInfoRepository.TableName"/>）。
    ///
    /// <para>
    /// 数据库文件放在「<b>&lt;所选 PDF 文件夹&gt;\AiAppData\MSIF_Parts.db</b>」：
    /// 跟着图纸文件夹走（一个项目一份库，拷走文件夹就带走了部品数据），
    /// 路径由 <see cref="PartBasicInfoRepository.ResolveDatabasePath(string)"/> 算出。
    /// </para>
    ///
    /// 与【AI 分析】（<see cref="PartAnalysisService"/>）的区别只在「数据从哪儿来」：
    ///   · AI 分析：plu_table.txt → 送 AI → 解析 AI 返回结果；
    ///   · CMD 分析：アッセンブリ図 的 01 CSV / 基本図 的 tables / 要領図 的 02 CSV
    ///     → 本工具自己的列名映射 → 部品明细。
    /// 入库方式、校验状态、部品信息画面的显示方式完全一致（同一 DB / 同一表）。
    ///
    /// 点一次【CMD 分析】依次执行 <b>第 0 步 + 最前面 1 步 + 第 1~6 步</b>（名字与日志前缀见 <see cref="CmdAnalysisSteps"/>，
    /// 详细说明见 <c>docs\CMD分析_步骤命名.md</c>）：
    /// <list type="number">
    ///   <item><b>第 0 步 特注品.json 维护</b>（<see cref="CmdTzJsonMaintainer"/>，<b>固定最先执行</b>）：
    ///         遍历 PDF 文件夹下文件名第 5 位是 <c>Z</c> 的 xlsx，<b>只处理 特注品.json 里还没有的文件</b>
    ///         （json 里已有这个文件的条目时跳过），让 AI 读取该文件补足 <c>classify\特注品.json</c>。
    ///         不碰数据库；</item>
    ///   <item><b>最前面 特注品 CSV 生成</b>（<see cref="CmdSpecialProductCsvExporter"/>，不占步骤编号）：
    ///         遍历 PDF 文件夹下的 <c>*.xlsx</c>，文件名第 5 位是 <c>Z</c>（特注品）的读部品表，
    ///         写 <c>AiAppData\&lt;文件名&gt;\特注品.csv</c>。<b>不碰数据库</b>；</item>
    ///   <item><b>第 1 步 装配图 / 基本図 / 要領図 部品入库</b>（旧称「阶段 A」；<see cref="CmdPartAnalyzer"/>）——
    ///         アッセンブリ図 读 <c>01_アッセンブリ図_部品機能情報.csv</c>；
    ///         基本図 读 CadPartSplitter 落盘的原始表格 <c>tables\table_NN.csv</c>
    ///         （表头同时含「番号」「部品名」的那张就是部品表；没有 tables 目录时退回
    ///         <c>01_基本図_部品機能情報.csv</c> / <c>01_アッセンブリ図_部品機能情報.csv</c>）；
    ///         要領図 读该要領図 自己的 <c>02_要領図_部品機能情報.csv</c>（登录到要領図 的図番下）。
    ///         基本図 的部品表「備考」列是<b>参照先</b>
    ///         （斜线分隔时按斜线拆条、前缀补全，见 <see cref="CmdPartAnalyzer.SplitReferenceTagRows"/>）；
    ///         部材名 按「部品名 → 部材部品マスタ」取；<b>框</b>部品（<c>縦枠</c> / <c>縦枠_TN</c>）的「員数」经
    ///         <see cref="BasicTypeQuantityTable"/>（タイプ名員数表）换成实际件数，<b>只有 2 件才</b>拆成
    ///         <c>右縦枠</c> / <c>左縦枠</c> 两行（1 件の <c>上枠</c> / <c>薄下枠</c> と五金件は 1 行のまま；
    ///         见 <see cref="CmdPartAnalyzer.SplitLeftRightMemberRows"/>）；
    ///         加工図 读 <c>tables\table_NN.csv</c> 的「見込み表」+「不带标题的部品表」→ 反序配对
    ///         （见 <see cref="CmdMachiningPartAnalyzer"/>）；</item>
    ///   <item><b>第 2 步 圈号拆分</b>（旧称「阶段 A2」；<see cref="CmdCalloutPartSplitter"/>）；</item>
    ///   <item><b>第 3 步 要領図部品追加</b>（旧称「阶段 B」；<see cref="CmdInstructionPartCollector"/>）；</item>
    ///   <item><b>第 4 步 特注品.json 部品追加</b>（<see cref="CmdTzPartCollector"/>）。</item>
    ///   <item><b>第 5 步 部品コード正規化</b>（<see cref="CmdPartCodeNormalizer"/>，含同図番内の重複チェック）。</item>
    ///   <item><b>第 6 步 使い分け自動設定</b>（<see cref="CmdUsageKindCollector"/>）。</item>
    /// </list>
    /// 这 6 步之前还有 <b><see cref="CmdAnalysisSteps.PrepareStep"/></b>（【开始分解】= CadPartSplitter 分割 +
    /// 本工具分解 + <c>classify\PdfInfoList.txt</c>），它不属于本按钮
    /// （它的编号也是 0，但和上面的「第 0 步 特注品.json 维护」是两回事）。
    ///
    /// 追加步骤（第 2 / 3 / 4 / 5 / 6 步，都只对 <c>classify\PdfInfoList.txt</c> 里「図面分类 = アッセンブリ図」的记录生效）：
    /// <list type="number">
    ///   <item><b>按圈号分割</b>（<see cref="CmdCalloutPartSplitter"/>）：对「来源标识 = アッセンブリ図」的行，
    ///         用「番号」在 <c>parts_info.json</c> 的 <c>callouts</c> 里找圈号（如 <c>text=4</c> / <c>display=④4</c>）；
    ///         圈号必须出现在 <b>index 不同</b>的零件图里，且这些零件图的 <c>texts</c> 整体互为包含（A ⊆ B / B ⊆ A），
    ///         才按坐标判排列方向（左右 / 上下）把方向加到部品名前并拆成多条；</item>
    ///   <item><b>追加要領図 部品</b>（<see cref="CmdInstructionPartCollector"/>）：顺着
    ///         <c>01_アッセンブリ図_要領図.csv</c> → 各要領図的 <c>02_要領図_部品機能情報.csv</c>，
    ///         把「品種命中装配图的品種」的部品行、以及「品種为空（所有品種共用）」的部品行
    ///         也登录到同一张表（図番 = アッセンブリ図、部品図番 = 要領図；备註 <c>品種：共通</c>）；</item>
    ///   <item><b>追加 特注品.json 部品</b>（<see cref="CmdTzPartCollector"/>）：读最前面生成的
    ///         <c>AiAppData\&lt;文件名&gt;\特注品.csv</c>（Excel 部品表的 CSV 版；一个都没有时退回
    ///         <c>classify\特注品.json</c>），
    ///         把「品種」命中装配图「品種」（清单「品種」列；老清单没有这一列时为「分类依据」）的明细
    ///         （部品名 / 枠区分 / 部品コード / 追加対応特注寸法）
    ///         登录到同一张表（図番 = アッセンブリ図、备註 <c>品種：…；特注寸法：…</c>）。</item>
    ///   <item><b>正規化部品コード</b>（<see cref="CmdPartCodeNormalizer"/>）：读 <c>部品マスタ\Tbl_部品マスタ.csv</c>，
    ///         用「色」把部品コード 里的颜色换成 <c>□</c>（<c>MEACC429</c> → <c>MEA□429</c>），
    ///         再把连续的符号压成一个 <c>□</c>（<c>MEA□□405</c> → <c>MEA□405</c>，只改这一列）。
    ///         换完和同図番 / 同页码 / 同番号 的另一行撞键的行跳过（= 重複チェック，记警告）。</item>
    ///   <item><b>設定使い分け</b>（<see cref="CmdUsageKindCollector"/>）：同一図番内「<b>部品名</b> / 区分 / 参照元 /
    ///         部品コード / H下限 / H上限 / W下限 / W上限」全相同的 2 行以上，按「部品コード」查
    ///         <c>hiroidashiData</c> 里的 <c>*.xlsx</c> 第 4 列（部品ｺｰﾄﾞ/形材番号）相同的行，
    ///         把第 12 列（使い分け）的值按顺序填到这些行上（只改这一列）。
    ///         <b>「部品名」也算在「同一部品」的判定里</b>：<c>右縦枠上部スペーサー</c> /
    ///         <c>左縦枠上部スペーサー</c> 这种按位置拆开的行部品名不同 → <b>不算同一部品</b>、
    ///         不成组，所以不会因为部品コード 相同就被填 使い分け。
    ///         填值前<b>逐行核对</b>该行记录在库里的部品コード 与拾い出し表那条明细的部品ｺｰﾄﾞ
    ///         （<c>□ / △ / ○ …</c> 按通配，<c>MEA□429</c> = <c>MEACC429</c>），对不上的行<b>不填</b>并记警告。
    ///         <b>放在部品コード 正規化（第 5 步）之后</b>：这时部品コード 已经是 <c>MEA□429</c> 这种写法，
    ///         和拾い出し表一致，查表最准。</item>
    /// </list>
    ///
    /// 执行范围由 <see cref="CmdAnalysisStepKind"/> 决定：主按钮【CMD 分析】传
    /// <see cref="CmdAnalysisStepKind.All"/>（一次跑完 最前面 1 步 + 第 1~6 步）；
    /// 界面上的六个子按钮各传一个值，只重跑其中一步（调试 / 单步重试用）；
    /// <see cref="CmdAnalysisStepKind.SpecialProductCsv"/> 没有界面按钮，供代码只跑「特注品 CSV 生成」。
    /// </summary>
    internal sealed class CmdPartAnalysisService
    {
        private readonly string _databasePath;

        /// <summary>调用方是否明确指定了数据库路径（false = 按分解输出目录 &lt;PDF 文件夹&gt;\AiAppData 自动决定）。</summary>
        private readonly bool _databasePathExplicit;

        public CmdPartAnalysisService(string databasePath)
        {
            _databasePathExplicit = !string.IsNullOrWhiteSpace(databasePath);
            _databasePath = _databasePathExplicit
                ? databasePath.Trim()
                : PartBasicInfoRepository.ResolveDatabasePath();
        }

        /// <summary>
        /// 构造时记下的数据库路径。
        /// 自动模式（构造时传空）下这只是打开前的默认值 —— 实际使用的路径在
        /// <see cref="AnalyzeAndSave"/> 里按分解输出目录（&lt;PDF 文件夹&gt;\AiAppData）决定。
        /// </summary>
        public string DatabasePath
        {
            get { return _databasePath; }
        }

        /// <summary>
        /// 分析一览中「アッセンブリ図」/「基本図」/「要領図」的 PDF 并登录到 SQLite，返回汇总结果。
        /// 每个 PDF 的数据来源：
        /// <list type="bullet">
        ///   <item>アッセンブリ図：&lt;输出根目录&gt;\&lt;図番号&gt;\01_アッセンブリ図_部品機能情報.csv
        ///     （多页 PDF 第 2 页起为 &lt;図番号&gt;_P2\ 下同名文件）；</item>
        ///   <item>基本図：&lt;输出根目录&gt;\&lt;図番号&gt;\tables\table_NN.csv —— CadPartSplitter 落盘的原始表格，
        ///     表头同时含「番号」「部品名」的那张才是部品表；没有 tables 目录时退回
        ///     <c>01_基本図_部品機能情報.csv</c> / <c>01_アッセンブリ図_部品機能情報.csv</c>；</item>
        ///   <item>要領図：&lt;输出根目录&gt;\&lt;図番号&gt;\02_要領図_部品機能情報.csv
        ///     （目录名可能带「要領図」，按図番前缀定位，见
        ///     <see cref="CmdInstructionPartCollector.LocateYoryoPartSources"/>）。</item>
        /// </list>
        /// <para>
        /// 基本図 的部品表「備考」列是<b>参照先</b>：斜线分隔时按斜线拆条（<see cref="CmdPartAnalyzer.SplitReferenceTagRows"/>），
        /// 每条「参照元」= 一个参照先（省略的前缀补全）。
        /// </para>
        /// </summary>
        /// <param name="classifications">一览（分类结果）数据。</param>
        /// <param name="outputDirectory">分解输出根目录（&lt;PDF 文件夹&gt;\AiAppData）。</param>
        /// <param name="onLog">日志回调（kind, message）。</param>
        public PartAnalysisSummary AnalyzeAndSave(IList<PdfClassification> classifications,
            string outputDirectory, Action<LogKind, string> onLog)
        {
            return AnalyzeAndSave(classifications, outputDirectory, onLog, CmdAnalysisStepKind.All);
        }

        /// <summary>
        /// 同上，但可以选择只执行其中一步（界面上的六个子按钮）：
        /// <list type="bullet">
        ///   <item><see cref="CmdAnalysisStepKind.All"/>：依次跑 最前面 1 步 + 第 1~6 步（= 主按钮【CMD 分析】）；</item>
        ///   <item><see cref="CmdAnalysisStepKind.SpecialProductCsv"/>：只跑「特注品 CSV 生成」（不写数据库）；</item>
        ///   <item><see cref="CmdAnalysisStepKind.Assembly"/>：只跑第 1 步 装配图部品入库；</item>
        ///   <item><see cref="CmdAnalysisStepKind.CalloutSplit"/>：只跑第 2 步 圈号拆分；</item>
        ///   <item><see cref="CmdAnalysisStepKind.YoryoAppend"/>：只跑第 3 步 要領図部品追加；</item>
        ///   <item><see cref="CmdAnalysisStepKind.TzAppend"/>：只跑第 4 步 特注品.json 部品追加。</item>
        ///   <item><see cref="CmdAnalysisStepKind.PartCode"/>：只跑第 5 步 部品コード正規化。</item>
        ///   <item><see cref="CmdAnalysisStepKind.UsageKind"/>：只跑第 6 步 使い分け自動設定。</item>
        /// </list>
        /// 第 2 / 3 / 4 / 5 / 6 步依赖第 1 步已经入库的行：数据库里没有该図番的行时只记一条警告，不做任何写库。
        /// </summary>
        /// <param name="classifications">一览（分类结果）数据。</param>
        /// <param name="outputDirectory">分解输出根目录（&lt;PDF 文件夹&gt;\AiAppData）。</param>
        /// <param name="onLog">日志回调（kind, message）。</param>
        /// <param name="stepKind">要执行的步骤（主按钮传 <see cref="CmdAnalysisStepKind.All"/>）。</param>
        public PartAnalysisSummary AnalyzeAndSave(IList<PdfClassification> classifications,
            string outputDirectory, Action<LogKind, string> onLog, CmdAnalysisStepKind stepKind)
        {
            return AnalyzeAndSave(classifications, outputDirectory, onLog, stepKind, false);
        }

        /// <summary>
        /// 同上（<paramref name="maintainTzJson"/> 已不再使用，保留只为兼容旧调用）：
        /// 第 0 步 · 特注品.json 维护由 <paramref name="stepKind"/> 决定 ——
        /// 主按钮 <see cref="CmdAnalysisStepKind.All"/> 时<b>固定最先执行</b>。
        /// <para>
        /// 第 0 步（<see cref="CmdTzJsonMaintainer"/>）：遍历 PDF 文件夹下文件名第 5 位是 <c>Z</c>
        /// 的 xlsx，<b>只处理 特注品.json 里还没有的文件</b>，让 AI 判定部品表里的条目是否要追加进
        /// <c>classify\特注品.json</c>，AI 说要加的才加。
        /// 它<b>排在「最前面 · 特注品 CSV 生成」之前</b>：json 先补全，后面那步与第 4 步都能读到更完整的内容。
        /// </para>
        /// <para>
        /// 只跑第 0 步（<see cref="CmdAnalysisStepKind.MaintainTzJson"/>）时到此结束，不写数据库。
        /// </para>
        /// </summary>
        /// <param name="classifications">一览（分类结果）数据。</param>
        /// <param name="outputDirectory">分解输出根目录（&lt;PDF 文件夹&gt;\AiAppData）。</param>
        /// <param name="onLog">日志回调（kind, message）。</param>
        /// <param name="stepKind">要执行的步骤（主按钮传 <see cref="CmdAnalysisStepKind.All"/>）。</param>
        /// <param name="maintainTzJson">已不再使用（保留只为兼容旧调用）。</param>
        public PartAnalysisSummary AnalyzeAndSave(IList<PdfClassification> classifications,
            string outputDirectory, Action<LogKind, string> onLog, CmdAnalysisStepKind stepKind,
            bool maintainTzJson)
        {
            if (string.IsNullOrWhiteSpace(outputDirectory) || !Directory.Exists(outputDirectory))
            {
                throw new DirectoryNotFoundException(
                    "找不到分解输出目录（请先执行【开始分解】）：" + outputDirectory);
            }

            // 部品基本信息数据库放在「所选 PDF 文件夹\AiAppData\MSIF_Parts.db」：
            // 跟着图纸文件夹走（一个项目一份库）。调用方明确指定了路径时用指定的
            string databasePath = _databasePathExplicit
                ? _databasePath
                : PartBasicInfoRepository.ResolveDatabasePath(outputDirectory);

            PartAnalysisSummary summary = new PartAnalysisSummary(databasePath);

            PartAnalysisService.ReportLog(onLog, LogKind.Info,
                "数据来源：" + CmdPartAnalyzer.LtStep1FileName + "（" + PdfCategoryNames.Assembly + "）/ " +
                CmdPartAnalyzer.TablesFolderName + "\\table_*.csv（" + PdfCategoryNames.Basic + " / " +
                PdfCategoryNames.Machining + "）/ " +
                CmdInstructionPartCollector.YoryoPartFileName + "（" + PdfCategoryNames.Instruction +
                "）—— CadPartSplitter 生成，不调用 AI");
            PartAnalysisService.ReportLog(onLog, LogKind.Info, "部品基本信息数据库：" + databasePath);
            bool runAssembly = stepKind == CmdAnalysisStepKind.All || stepKind == CmdAnalysisStepKind.Assembly;
            bool runCalloutSplit = stepKind == CmdAnalysisStepKind.All || stepKind == CmdAnalysisStepKind.CalloutSplit;
            bool runYoryoAppend = stepKind == CmdAnalysisStepKind.All || stepKind == CmdAnalysisStepKind.YoryoAppend;
            bool runTzAppend = stepKind == CmdAnalysisStepKind.All || stepKind == CmdAnalysisStepKind.TzAppend;
            bool runUsageKind = stepKind == CmdAnalysisStepKind.All || stepKind == CmdAnalysisStepKind.UsageKind;
            bool runPartCode = stepKind == CmdAnalysisStepKind.All || stepKind == CmdAnalysisStepKind.PartCode;
            bool runSpecialProductCsv = stepKind == CmdAnalysisStepKind.All ||
                stepKind == CmdAnalysisStepKind.SpecialProductCsv;

            // 第 0 步：主按钮【CMD 分析】（All）固定最先执行（界面上已经没有开关了）；
            // 单独点【第 0 步 · 特注品.json 维护】按钮时也只跑这一步；
            // 其它单步按钮不会连带跑第 0 步（maintainTzJson 参数已不再使用，保留只为兼容旧调用）
            bool runMaintainTzJson = stepKind == CmdAnalysisStepKind.MaintainTzJson ||
                stepKind == CmdAnalysisStepKind.All;

            PartAnalysisService.ReportLog(onLog, LogKind.Info, CmdAnalysisSteps.DescribeRun(stepKind));

            // 第 0 步（主按钮固定最先执行 / 也可单独执行）：文件名第 5 位是 Z 的 xlsx →
            // 只对 特注品.json 里还没有的文件让 AI 读取并补足 classify\特注品.json
            // 排在「最前面 · 特注品 CSV 生成」之前：json 先补全，那一步与第 4 步都能读到更完整的内容
            if (runMaintainTzJson)
            {
                MaintainTzJson(outputDirectory, onLog);

                // 只跑这一步（分步执行）：到这里结束，不写数据库
                if (stepKind == CmdAnalysisStepKind.MaintainTzJson)
                {
                    return summary;
                }
            }

            // 最前面：文件名第 5 位是 Z（特注品）的 xlsx → AiAppData\<文件名>\特注品.csv
            // 不依赖数据库，所以在挑选「アッセンブリ図」之前执行（没有装配图也会生成 CSV）
            if (runSpecialProductCsv)
            {
                ExportSpecialProductCsv(outputDirectory, onLog);

                // 只跑这一步（分步执行）：到这里结束，不写数据库
                if (stepKind == CmdAnalysisStepKind.SpecialProductCsv)
                {
                    return summary;
                }
            }

            List<PdfClassification> targets = PartAnalysisService.SelectAssemblyTargets(classifications);
            // 基本図 也做第 1 步：基本図 的部品表「備考」列写着参照先（如 H310C10004/C10011/C10018），
            // 入库时按斜线拆条、每条「参照元」= 一个参照先（见 CmdPartAnalyzer.SplitReferenceTagRows）
            List<PdfClassification> basicTargets = PartAnalysisService.SelectBasicTargets(classifications);
            // 加工図 也做第 1 步：見込み表（表头含「見込み」）与「不带标题的部品表」反序配对
            // （见 CmdMachiningPartAnalyzer）
            List<PdfClassification> machiningTargets =
                PartAnalysisService.SelectMachiningTargets(classifications);
            // 要領図 也做第 1 步：读该要領図 自己的 02_要領図_部品機能情報.csv，
            // 登录到要領図 的図番下（第 3 步仍负责把同一份明细挂到装配图名下）
            List<PdfClassification> instructionTargets =
                PartAnalysisService.SelectInstructionTargets(classifications);

            if (targets.Count == 0 && basicTargets.Count == 0 && machiningTargets.Count == 0 &&
                instructionTargets.Count == 0)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Warning,
                    "一览中没有分类为「" + PdfCategoryNames.Assembly + "」/「" +
                    PdfCategoryNames.Basic + "」/「" + PdfCategoryNames.Machining + "」/「" +
                    PdfCategoryNames.Instruction + "」的 PDF，无需分析。");

                return summary;
            }

            summary.TargetCount = targets.Count + basicTargets.Count + machiningTargets.Count +
                instructionTargets.Count;

            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                "待分析「{0}」PDF：{1} 个 / 「{2}」PDF：{3} 个 / 「{4}」PDF：{5} 个 / 「{6}」PDF：{7} 个",
                PdfCategoryNames.Assembly, targets.Count,
                PdfCategoryNames.Basic, basicTargets.Count,
                PdfCategoryNames.Machining, machiningTargets.Count,
                PdfCategoryNames.Instruction, instructionTargets.Count));

            using (PartBasicInfoRepository repository = new PartBasicInfoRepository(databasePath))
            {
                if (!string.IsNullOrEmpty(PartBasicInfoRepository.LastMigrationMessage))
                {
                    PartAnalysisService.ReportLog(onLog, LogKind.Info,
                        "  " + PartBasicInfoRepository.LastMigrationMessage);
                }

                if (!runAssembly && targets.Count == 0)
                {
                    // 只有基本図（没有アッセンブリ図）：第 2~6 步都以アッセンブリ図 为对象，直接结束
                    PartAnalysisService.ReportLog(onLog, LogKind.Info,
                        "没有「" + PdfCategoryNames.Assembly + "」的 PDF，第 2~6 步跳过。");

                    return summary;
                }

                if (!runAssembly && !HasSavedRows(repository, targets))
                {
                    // 第 2 / 3 / 4 / 5 / 6 步都依赖第 1 步写入的行：一行都没有就只提示，不做任何写库
                    PartAnalysisService.ReportLog(onLog, LogKind.Warning, string.Format(
                        "数据库中还没有这些図番的部品行，请先执行 {0}。", CmdAnalysisSteps.AssemblyStep.Label));

                    return summary;
                }

                if (runAssembly)
                {
                    CmdPartAnalyzer analyzer = new CmdPartAnalyzer();

                    // 第 1 步：装配图 / 基本図 / 加工図 / 要領図 部品入库（读部品表 → 建行 → xy.txt 校验 → 入库）
                    PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Empty);
                    PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                        "{0}读 {1}（{2}）/ {3}\\table_*.csv（{4} / {5}）/ {6}（{7}）→ 建行 → {8} 校验 → 入库" +
                        "（{9} 个 PDF：{10} + {11} + {12} + {13}）",
                        CmdAnalysisSteps.AssemblyStep.LogHeader, CmdPartAnalyzer.LtStep1FileName,
                        PdfCategoryNames.Assembly, CmdPartAnalyzer.TablesFolderName, PdfCategoryNames.Basic,
                        PdfCategoryNames.Machining,
                        CmdInstructionPartCollector.YoryoPartFileName, PdfCategoryNames.Instruction,
                        PdfSplitService.XyFileName,
                        targets.Count + basicTargets.Count + machiningTargets.Count + instructionTargets.Count,
                        targets.Count, basicTargets.Count, machiningTargets.Count, instructionTargets.Count));

                    int total = targets.Count + basicTargets.Count + machiningTargets.Count +
                        instructionTargets.Count;
                    int index = 0;

                    foreach (PdfClassification item in targets)
                    {
                        index++;
                        AnalyzeFile(item, index, total, outputDirectory, analyzer, repository, summary,
                            onLog, PdfCategory.Assembly);
                    }

                    // 基本図 的部材名：部品名 → 部材部品マスタ（左右通用の総称在后面的左右拆条里再拆）
                    MemberPartCatalog memberPartCatalog = null;

                    if (basicTargets.Count > 0)
                    {
                        List<string> catalogNotes = new List<string>();
                        memberPartCatalog = MemberPartCatalogLoader.LoadFor(outputDirectory, catalogNotes);

                        foreach (string note in catalogNotes)
                        {
                            PartAnalysisService.ReportLog(onLog, LogKind.Info, "  " + note);
                        }

                        if (memberPartCatalog.IsEmpty)
                        {
                            PartAnalysisService.ReportLog(onLog, LogKind.Warning,
                                "  部材部品マスタ 为空：基本図 的部材名留空（写库时填「その他」），左右拆条跳过");
                        }
                    }

                    // 基本図：備考 的参照先（斜线分隔）按斜线拆条；部品名 是左右通用の総称时再按左右拆条
                    foreach (PdfClassification item in basicTargets)
                    {
                        index++;
                        AnalyzeFile(item, index, total, outputDirectory, analyzer, repository, summary,
                            onLog, PdfCategory.Basic, memberPartCatalog);
                    }

                    // 加工図：見込み表 + 不带标题的部品表 → 反序配对（CmdMachiningPartAnalyzer）
                    foreach (PdfClassification item in machiningTargets)
                    {
                        index++;
                        AnalyzeFile(item, index, total, outputDirectory, analyzer, repository, summary,
                            onLog, PdfCategory.Machining);
                    }

                    // 要領図：读该要領図 自己的 02_要領図_部品機能情報.csv（登录到要領図 的図番下）
                    foreach (PdfClassification item in instructionTargets)
                    {
                        index++;
                        AnalyzeFile(item, index, total, outputDirectory, analyzer, repository, summary,
                            onLog, PdfCategory.Instruction);
                    }
                }

                // 第 2 步：按 parts_info.json 的圈号（callouts）把アッセンブリ図 的部品行按位置分割
                if (runCalloutSplit)
                {
                    SplitAssemblyParts(targets, outputDirectory, repository, summary, onLog);
                }

                // 第 3 步：要領図（02_要領図_部品機能情報.csv）的部品挂到アッセンブリ図 上
                if (runYoryoAppend)
                {
                    CollectInstructionParts(targets, outputDirectory, repository, summary, onLog);
                }

                // 第 4 步：classify\特注品.json（Excel 部品表）里品種命中分类依据的明细挂到アッセンブリ図 上
                if (runTzAppend)
                {
                    AppendTzParts(targets, outputDirectory, repository, summary, onLog);
                }

                // 第 5 步：按部品マスタ 的「色」把部品コード 的颜色换成 □、连续符号压成一个 □
                //        （换完和同図番 / 同页码 / 同番号 的另一行撞键的行跳过 = 重複チェック）
                if (runPartCode)
                {
                    NormalizePartCodes(targets, outputDirectory, repository, summary, onLog);
                }

                // 第 6 步：同一図番内 7 个字段全同的多行 → 按（正規化後の）部品コード 查 hiroidashiData 的 xlsx → 填「使い分け」
                //        放在第 5 步之后：部品コード 已经统一成 MEA□429 这种写法，和拾い出し表一致
                if (runUsageKind)
                {
                    AssignUsageKinds(targets, outputDirectory, repository, summary, onLog);
                }
            }

            return summary;
        }

        /// <summary>
        /// 【第 0 步】特注品.json 维护（主按钮【CMD 分析】固定最先执行）：PDF 文件夹下文件名第 5 位是 <c>Z</c>
        /// 的 xlsx → 读部品表 → 用 AI 判定哪些条目要追加进 <c>classify\特注品.json</c>
        /// （AI 说要加的才加，见 <see cref="CmdTzJsonMaintainer"/>）。
        /// <para>
        /// <b>只补 json 里还没有的文件</b>：某个特注品 Excel 在 <c>特注品.json</c> 里已经有条目时，
        /// 这个文件连 Excel 都不读、也不送 AI（见 <see cref="CmdTzJsonMaintainer"/>）。
        /// </para>
        /// <para>
        /// 没配 AI 接口密钥 / <c>特注品.json</c> 解析失败时只记日志，<b>不动 特注品.json</b>。
        /// <c>特注品.json</c> 还不存在时按<b>「作成名」</b>处理：AI 不再判断「追加」，而是把部品表里
        /// 属于特注品的条目全部列出，用来新建这份 json（一条都没给出时不建空文件）。
        /// 这一步<b>不碰数据库</b>，也不依赖第 1 步的结果。
        /// </para>
        /// </summary>
        private static void MaintainTzJson(string outputDirectory, Action<LogKind, string> onLog)
        {
            string root = outputDirectory.TrimEnd(Path.DirectorySeparatorChar,
                Path.AltDirectorySeparatorChar);
            string pdfDirectory = Path.GetDirectoryName(root);
            string classifyDirectory = CmdTzPartCollector.GetClassifyDirectory(root);
            string jsonPath = Path.Combine(classifyDirectory, CmdTzPartCollector.FileName);

            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Empty);
            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                "{0}扫描 {1} 下的 xlsx（文件名第 {2} 位是 {3} = 特注品）→ 交给 AI 处理 {4}" +
                "（只处理 json 里还没有的文件；已存在=判定追加 / 还没存在=作成名）",
                CmdAnalysisSteps.MaintainTzJsonStep.LogHeader, pdfDirectory,
                CmdSpecialProductRule.DrawingNoPosition, CmdSpecialProductRule.DrawingNoMark, jsonPath));

            AiApiOptions aiOptions = AiApiOptions.FromConfiguration();

            if (aiOptions == null || !aiOptions.IsConfigured)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Warning,
                    "  未配置 AI 接口密钥，第 0 步跳过（" + CmdTzPartCollector.FileName +
                    " 不变；可在【AI 设置】里配置）");
                return;
            }

            PartAnalysisService.ReportLog(onLog, LogKind.Info,
                "  AI：" + aiOptions.Describe() + " → 由 AI 判断哪些部品要追加");
            PartAnalysisService.ReportLog(onLog, LogKind.Info,
                "  AI 提示语：" + TzJsonMaintainPromptStore.Load().Source);

            // 作成名：还没有 特注品.json 时，AI 的活不是「判断追加」而是「把特注品条目全部列出 → 新建」
            bool jsonExists = File.Exists(jsonPath);

            PartAnalysisService.ReportLog(onLog, LogKind.Info, jsonExists
                ? "  " + CmdTzPartCollector.FileName + " 已存在 → 由 AI 判断哪些部品要追加"
                : "  还没有 " + CmdTzPartCollector.FileName + " → 作成名：由 AI 从部品表建一份新的" +
                  "（AI 不给条目时按部品表原样作成）");

            CmdTzJsonMaintainResult result = CmdTzJsonMaintainer.Run(pdfDirectory, classifyDirectory,
                aiOptions, onLog);

            if (!string.IsNullOrEmpty(TzJsonMaintainPromptStore.LastLoadError))
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Warning,
                    "  " + TzJsonMaintainPromptStore.LastLoadError);
            }

            foreach (string note in result.Notes)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Info, "  提示：" + note);
            }

            PartAnalysisService.ReportLog(onLog,
                result.AddedRowCount > 0 ? LogKind.Success : LogKind.Info,
                string.Format(
                    "  完成：扫描 {0} 个 Excel（特注品 {1} 个），AI 调用 {2} 次，追加 {3} 条" +
                    "（不追加 {4} 个 / 重复跳过 {5} 条 / json 已有跳过 {6} 个文件 / 失败 {7} 个）{8}",
                    result.ScannedFileCount, result.SpecialProductFileCount, result.AiCallCount,
                    result.AddedRowCount, result.AiRejectedFileCount, result.SkippedDuplicateCount,
                    result.ExistingFileSkippedCount, result.AiFailedFileCount,
                    result.JsonCreated
                        ? "，已新建 " + result.TzJsonPath
                        : result.Written ? "，已写回 " + result.TzJsonPath : "，未写文件"));

            // “AI 调用 0 次”容易被当成故障：这里直接说清是哪种情况
            if (result.AiCallCount == 0)
            {
                string noAiReason;

                if (result.SpecialProductFileCount == 0)
                {
                    noAiReason = "文件名第 " + CmdSpecialProductRule.DrawingNoPosition + " 位是 " +
                        CmdSpecialProductRule.DrawingNoMark + " 的 Excel 一个都没有";
                }
                else if (result.ExistingFileSkippedCount > 0 &&
                    result.ExistingFileSkippedCount == result.SpecialProductFileCount)
                {
                    // 全部特注品文件在 json 里都已经有条目：不是故障，是「只补没有的文件」的正常结果
                    noAiReason = string.Format(
                        "特注品 Excel {0} 个在 {1} 里都已经有条目（只补 json 里还没有的文件），全部跳过",
                        result.SpecialProductFileCount, CmdTzPartCollector.FileName);
                }
                else
                {
                    noAiReason = string.Format(
                        "特注品 Excel 有 {0} 个，但部品表都没读到明细" +
                        "（见上面的提示：读不到部品表就不会送 AI）",
                        result.SpecialProductFileCount);
                }

                PartAnalysisService.ReportLog(onLog, LogKind.Warning, "  本次没有调用 AI：" + noAiReason);
            }
        }

        /// <summary>
        /// 【最前面】特注品 CSV 生成：遍历 PDF 文件夹（&lt;outputDirectory&gt; 的上一级）下的 <c>*.xlsx</c>，
        /// 文件名第 5 位是 <c>Z</c>（特注品）的读部品表 → 写
        /// <c>&lt;outputDirectory&gt;\&lt;文件名&gt;\特注品.csv</c>（见 <see cref="CmdSpecialProductCsvExporter"/>）。
        /// <para>
        /// 配置了 AI 接口密钥时还会做<b>AI 补足</b>：让 AI 读该図番的 <c>plu_table.txt</c>，
        /// 先补 Excel 里空着的字段 / 缺的部品，再补「追加対応特注寸法」，
        /// 并把最终内容同步进 <c>classify\特注品.json</c>（Excel 已有的值一律不动）。
        /// 没配密钥时与原来完全一样（不联网）。
        /// </para>
        /// 这一步<b>不碰数据库</b>，也不依赖第 1 步的结果。
        /// </summary>
        private static void ExportSpecialProductCsv(string outputDirectory, Action<LogKind, string> onLog)
        {
            // 尾部分隔符先去掉：Path.GetDirectoryName("…\AiAppData\") 得到的是 "…\AiAppData"，
            // 不是「AiAppData 的上一级」，扫描目录 / 日志就会错位
            string root = outputDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string pdfDirectory = Path.GetDirectoryName(root);

            // <文件名> 只是日志里给人看的占位符：不能走 Path.Combine ——
            // '<' '>' 属于非法路径字符，Path.Combine 会抛 ArgumentException
            // 「パスに無効な文字が含まれています。」（这一段只用来拼日志文字，不参与真正的文件读写）
            string metaFolder = Path.GetFileName(root);
            string relativePath = metaFolder + "\\<文件名>\\" + CmdSpecialProductCsvExporter.CsvFileName;

            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Empty);
            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                "{0}扫描 {1} 下的 xlsx（文件名第 {2} 位是 {3} = 特注品）→ {4}",
                CmdAnalysisSteps.SpecialProductCsvStep.LogHeader, pdfDirectory,
                CmdSpecialProductRule.DrawingNoPosition, CmdSpecialProductRule.DrawingNoMark,
                relativePath));

            // AI 补足（可选）：没配置密钥时只写 Excel 读到的内容（保持原来不联网的行为）
            AiApiOptions aiOptions = AiApiOptions.FromConfiguration();
            bool useAi = aiOptions != null && aiOptions.IsConfigured;

            if (useAi)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Info,
                    "  AI 补足：启用（" + aiOptions.Describe() +
                    "）→ 只补 Excel 读不到的字段 / 部品 / 特注寸法");
                PartAnalysisService.ReportLog(onLog, LogKind.Info,
                    "  AI 提示语：" + SpecialProductPromptStore.Load().Source);
            }
            else
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Info,
                    "  AI 补足：未配置 API Key，跳过（只写 Excel 读到的内容；可在【AI 设置】里配置）");

                // 「未配置密钥」也可能只是表象（用户设置文件 / App.config 读取失败），把原因一并写进日志
                if (!string.IsNullOrEmpty(AiApiOptions.LastSettingsError))
                {
                    PartAnalysisService.ReportLog(onLog, LogKind.Warning,
                        "  AI 设置文件读取失败：" + AiApiOptions.LastSettingsError);
                }

                if (!string.IsNullOrEmpty(AiApiOptions.LastConfigurationError))
                {
                    PartAnalysisService.ReportLog(onLog, LogKind.Warning,
                        "  App.config 读取失败：" + AiApiOptions.LastConfigurationError);
                }
            }

            CmdSpecialProductCsvResult result = CmdSpecialProductCsvExporter.Export(pdfDirectory,
                root, useAi ? aiOptions : null);

            if (useAi && !string.IsNullOrEmpty(SpecialProductPromptStore.LastLoadError))
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Warning,
                    "  " + SpecialProductPromptStore.LastLoadError);
            }

            foreach (string note in result.Notes)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Info, "  提示：" + note);
            }

            if (result.SpecialProductFileCount == 0)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                    "  没有文件名第 {0} 位是 {1} 的 xlsx（扫描 {2} 个），未生成 {3}",
                    CmdSpecialProductRule.DrawingNoPosition, CmdSpecialProductRule.DrawingNoMark,
                    result.ScannedFileCount, CmdSpecialProductCsvExporter.CsvFileName));

                return;
            }

            PartAnalysisService.ReportLog(onLog, LogKind.Success, string.Format(
                "  特注品 xlsx {0} 个 → {1} {2} 个（明细 {3} 行）",
                result.SpecialProductFileCount, CmdSpecialProductCsvExporter.CsvFileName,
                result.WrittenFiles.Count, result.RowCount));

            if (result.AiCallCount > 0 || result.AiFailedFileCount > 0)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                    "  AI 补足：{0} 个文件有补充（字段 {1} 个 / 新行 {2} 条 / 特注寸法 {3} 条），" +
                    "调用 AI {4} 次{5}",
                    result.AiAppliedFileCount, result.AiFieldCount, result.AiNewRowCount,
                    result.AiSpecialSizeCount, result.AiCallCount,
                    result.AiFailedFileCount > 0
                        ? "，失败 " + result.AiFailedFileCount + " 个"
                        : string.Empty));
            }

            int shown = 0;

            foreach (string path in result.WrittenFiles)
            {
                if (shown >= 10)
                {
                    PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format("  …（其余 {0} 个略）",
                        result.WrittenFiles.Count - shown));

                    break;
                }

                PartAnalysisService.ReportLog(onLog, LogKind.Info, "  " + path);
                shown++;
            }
        }

        /// <summary>
        /// 数据库里是否已经有这些図番的部品行 —— 第 2 / 3 / 4 / 5 / 6 步单独执行前的前置检查。
        /// 任意一个図番有行即视为第 1 步执行过（各図番的处理互不影响）。
        /// </summary>
        private static bool HasSavedRows(PartBasicInfoRepository repository, IList<PdfClassification> targets)
        {
            if (repository == null || targets == null)
            {
                return false;
            }

            foreach (PdfClassification item in targets)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Stem))
                {
                    continue;
                }

                if (new List<PartBasicInfo>(repository.Query(item.Stem)).Count > 0)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 处理单个 PDF：定位部品表 → 解析 → 入库。
        /// <list type="bullet">
        ///   <item>アッセンブリ図：CadPartSplitter 的规范清单 <c>01_アッセンブリ図_部品機能情報.csv</c>；</item>
        ///   <item>基本図：CadPartSplitter 的 <c>tables\table_NN.csv</c> —— 图面上每张「有线表格」逐张落盘，
        ///     表头同时含「番号」「部品名」的那张就是部品表（见 <see cref="CmdPartAnalyzer.LocateTableSources"/>）；
        ///     没有 tables 目录（老分解结果 / <c>--no-tables</c>）时退回规范清单
        ///     <c>01_基本図_部品機能情報.csv</c> / <c>01_アッセンブリ図_部品機能情報.csv</c>。</item>
        ///   <item>要領図：该要領図 自己的 <c>02_要領図_部品機能情報.csv</c>
        ///     （见 <see cref="CmdInstructionPartCollector.LocateYoryoPartSources"/>）——
        ///     直接登录到要領図 的図番下，打开要領図 的【部品信息】时就能看到自己的明细。</item>
        /// </list>
        /// <para>
        /// <paramref name="category"/> = 基本図 时，部品表「備考」列是<b>参照先</b>：
        /// 部材名算好之后按斜线拆条（<see cref="CmdPartAnalyzer.SplitReferenceTagRows"/>），
        /// 每条「参照元」= 一个参照先（省略的前缀补全）；再把「図紙上画了 2 件」の<b>框</b>部品
        /// （<c>縦枠</c> / <c>縦枠_TN</c> …）拆成 <c>右…</c> / <c>左…</c> 两行
        /// （件数由 <see cref="BasicTypeQuantityTable"/> 按タイプ名員数表 换算；
        /// 1 件の <c>上枠</c> / <c>薄下枠</c> と五金件は拆らない —
        /// <see cref="CmdPartAnalyzer.SplitLeftRightMemberRows"/>）。
        /// </para>
        /// </summary>
        /// <param name="category">
        /// 图纸分类：アッセンブリ図 / 基本図 / 加工図 / 要領図。
        /// 基本図 时「備考」列按参照先拆条、部品名 按部材部品マスタ 填部材名并按左右拆条；
        /// 加工図 时读 <c>tables\table_NN.csv</c> 的見込み表 + 不带标题的部品表（反序配对，见
        /// <see cref="CmdMachiningPartAnalyzer"/>）；
        /// 要領図 时读该要領図 自己的 <c>02_要領図_部品機能情報.csv</c>，登录到要領図 的図番下。
        /// </param>
        /// <param name="memberPartCatalog">
        /// 基本図 用的部材部品マスタ（<see cref="MemberPartCatalogLoader.LoadFor"/> 的结果）；
        /// 其它分类 / 读不到マスタ 时为 <c>null</c>。
        /// </param>
        private static void AnalyzeFile(PdfClassification item, int index, int total, string outputDirectory,
            CmdPartAnalyzer analyzer, PartBasicInfoRepository repository, PartAnalysisSummary summary,
            Action<LogKind, string> onLog, PdfCategory category, MemberPartCatalog memberPartCatalog = null)
        {
            string stem = Path.GetFileNameWithoutExtension(item.FilePath);
            bool isBasic = category == PdfCategory.Basic;
            bool isMachining = category == PdfCategory.Machining;
            bool isInstruction = category == PdfCategory.Instruction;
            string sourceKind = isBasic
                ? PartSourceKind.CmdBasic
                : (isMachining
                    ? PartSourceKind.CmdMachining
                    : (isInstruction ? PartSourceKind.CmdYoryo : PartSourceKind.CmdAssembly));
            string sourceTag = isBasic
                ? PartSourceTag.CmdBasic
                : (isMachining
                    ? PartSourceTag.CmdMachining
                    : (isInstruction ? PartSourceTag.CmdYoryo : PartSourceTag.CmdAssembly));
            string fileName = isBasic
                ? CmdPartAnalyzer.BasicStep1FileName
                : (isInstruction
                    ? CmdInstructionPartCollector.YoryoPartFileName
                    : CmdPartAnalyzer.LtStep1FileName);
            string fallbackFileName = isBasic
                ? CmdPartAnalyzer.LtStep1FileName
                : (isInstruction
                    ? CmdInstructionPartCollector.LegacyYoryoPartFileName
                    : CmdPartAnalyzer.LegacyLtStep1FileName);

            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format("[{0}/{1}] CMD 分析：{2}（{3}）",
                index, total, item.FileName, PdfCategoryNames.GetName(category)));

            string pdfOutputDirectory = PdfSplitService.GetPdfOutputDirectory(outputDirectory, stem);

            // 基本図 / 加工図：部品表在 CadPartSplitter 的 tables\table_NN.csv 里 —— CadPartSplitter 只为
            // アッセンブリ図 合成 01_アッセンブリ図_部品機能情報.csv，基本図 / 加工図 没有对应的规范清单，
            // 但图面上每张「有线表格」都逐张落盘了
            // （基本図：表头含 番号 + 部品名 的那张是部品表；
            //   加工図：表头含「見込み」的是見込み表 + 表題欄里不带标题的部品表，反序配对）。
            // 老分解结果没有 tables 目录时基本図 退回规范清单（01_基本図_…csv / 01_アッセンブリ図_…csv）；
            // 加工図 没有可退回的规范清单（没有 tables 就记「找不到」）。
            // 要領図：读该要領図 自己的 02_要領図_部品機能情報.csv（CadPartSplitter 生成；
            // 目录名常带「要領図」，按図番前缀定位，见 CmdInstructionPartCollector.LocateYoryoPartSources）。
            List<CmdPartSource> sources = isBasic || isMachining
                ? CmdPartAnalyzer.LocateTableSources(outputDirectory, stem)
                : (isInstruction
                    ? CmdInstructionPartCollector.LocateYoryoPartSources(outputDirectory, stem)
                    : CmdPartAnalyzer.LocateSources(outputDirectory, stem, fileName, fallbackFileName));

            if (sources.Count == 0 && isBasic)
            {
                sources = CmdPartAnalyzer.LocateSources(outputDirectory, stem, fileName, fallbackFileName);
            }

            if (sources.Count == 0)
            {
                string expected = isBasic || isMachining
                    ? Path.Combine(pdfOutputDirectory, CmdPartAnalyzer.TablesFolderName, "table_*.csv")
                    : (isInstruction
                        ? Path.Combine(pdfOutputDirectory, fileName) +
                          "（也查找输出目录下以「" + stem + "」开头的文件夹）"
                        : Path.Combine(pdfOutputDirectory, fileName));

                summary.MissingTableFileCount++;
                summary.Files.Add(new PartAnalysisFileResult(item.FilePath, stem,
                    PartAnalysisFileStatus.MissingLtStep1File, 0, 0, "缺少数据文件：" + expected));

                PartAnalysisService.ReportLog(onLog, LogKind.Warning, "  跳过：找不到 " + expected);
                PartAnalysisService.ReportLog(onLog, LogKind.Warning,
                    "        请在【开始分解】时勾选「先调用 CadPartSplitter」（并确认 " +
                    CadPartSplitterRunner.ExeFileName + " 已部署），或手工把该文件放到上面的路径。");

                return;
            }

            bool fromTableCsv = sources[0].ScanHeader;

            if (fromTableCsv)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(isMachining
                        ? "  部品表来源：{0} 下 {1} 张表格 CSV（見込み表 + 不带标题的部品表，反序配对）"
                        : "  部品表来源：{0} 下 {1} 张表格 CSV（只收表头含「番号 + 部品名」的表）",
                    CmdPartAnalyzer.TablesFolderName, sources.Count));
            }

            else if (isInstruction)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                    "  部品表来源：{0}（{1} 个文件；按表头列名映射）",
                    CmdInstructionPartCollector.YoryoPartFileName, sources.Count));
            }

            // xy.txt 也按図番前缀找：CadPartSplitter 的目录名可能带「要領図」等分类名
            string xyPath = CmdInstructionPartCollector.LocateOutputFile(outputDirectory, stem,
                PdfSplitService.XyFileName);

            if (string.IsNullOrEmpty(xyPath))
            {
                xyPath = Path.Combine(pdfOutputDirectory, PdfSplitService.XyFileName);
            }

            try
            {
                // 加工図：見込み表 + 不带标题的部品表 → 反序配对（CmdMachiningPartAnalyzer）；
                // 其它分类：读表格 / 规范清单（CmdPartAnalyzer）
                CmdPartAnalysisResult result = isMachining
                    ? new CmdMachiningPartAnalyzer().Analyze(item.FilePath, sources, sourceKind, sourceTag)
                    : analyzer.Analyze(item.FilePath, sources, xyPath, sourceKind, sourceTag);

                foreach (string note in result.Notes)
                {
                    PartAnalysisService.ReportLog(onLog, LogKind.Info, "  提示：" + note);
                }

                if (result.Parts.Count == 0)
                {
                    string sourceLabel = fromTableCsv
                        ? CmdPartAnalyzer.TablesFolderName + "\\table_*.csv"
                        : fileName;

                    summary.NoDataFileCount++;
                    summary.Files.Add(new PartAnalysisFileResult(item.FilePath, result.DrawingNo,
                        PartAnalysisFileStatus.NoPartData, 0, 0,
                        "未从 " + sourceLabel + " 读到部品明细"));

                    PartAnalysisService.ReportLog(onLog, LogKind.Warning, isMachining
                        ? "  未读到部品明细（tables 里没有表头含「" + CmdMachiningPartAnalyzer.MitokomiHeader +
                          "」的表，或没有可配对的部品表行）"
                        : (fromTableCsv
                            ? "  未读到部品明细（tables 里没有表头含「番号 + 部品名」的表）"
                            : "  未读到部品明细（表头可能不含「部品名 / 部品コード」列）"));

                    return;
                }

                // 部材名：
                //   基本図：部品名 → 部材部品マスタ（縦枠 → 縦枠、上レール → 上ﾚｰﾙ、薄下枠 → 下枠）；
                //           「縦枠」这种图上只写总称、实际分左右的行，后面再按マスタ拆成右 / 左两行。
                //   アッセンブリ図：用「番号」在 parts_info.json 的 callouts 里找圈号，取该圈号所在零件图的
                //           texts（去掉数字、去掉「XX部」）用 | 连接（例：番号 4 → 縦枠）；
                //           取得的同时按 connJP1 / T_M_MergeName 置换一次（例：鴨居 → 上枠）。
                //   要領図 / 加工図：没有可信的「番号」（按出现顺序补的），不去查圈号，部材名留空
                //           （写库时统一填「その他」）。
                int memberNamed;

                if (isInstruction || isMachining)
                {
                    memberNamed = 0;
                }
                else if (isBasic)
                {
                    memberNamed = ApplyBasicMemberNames(result.Parts, memberPartCatalog, onLog);
                }
                else
                {
                    memberNamed = ApplyMemberNames(outputDirectory, stem, result.Parts, onLog);
                }

                // 基本図：先按備考 的参照先（斜线分隔）1 行拆多条，再把「縦枠 / 縦枠_TN」这种
                // 框部品里図紙上画了 2 件的拆成右 / 左两行（最终一行 = 参照先 × 左右）。
                List<PartBasicInfo> rows = new List<PartBasicInfo>(result.Parts);
                int splitGroups = 0;
                int splitRows = 0;
                int positionSplitGroups = 0;
                int positionSplitRows = 0;

                if (isBasic)
                {
                    rows = CmdPartAnalyzer.SplitReferenceTagRows(rows, out splitGroups, out splitRows);

                    // 部品表「員数」是 A〜E 的类型代号，实际件数去 tables 里的タイプ名員数表查：
                    // 只有「框部品 且 2 件」才拆左右（1 件の 上枠 / 薄下枠、五金件は 1 行のまま）
                    List<string> quantityNotes = new List<string>();
                    BasicTypeQuantityTable quantityTable = BasicTypeQuantityTable.LoadFor(sources, quantityNotes);

                    foreach (string note in quantityNotes)
                    {
                        PartAnalysisService.ReportLog(onLog, LogKind.Info, "  提示：" + note);
                    }

                    if (!quantityTable.IsEmpty)
                    {
                        PartAnalysisService.ReportLog(onLog, LogKind.Info,
                            "  タイプ名員数表：" + quantityTable.Describe() +
                            "（左右拆条只在件数 = 2 的框部品上生效）");
                    }
                    else
                    {
                        PartAnalysisService.ReportLog(onLog, LogKind.Info,
                            "  タイプ名員数表 が見つからないため、框部品の左右拆条は「員数」が数字の行だけ判定します");
                    }

                    rows = CmdPartAnalyzer.SplitLeftRightMemberRows(rows, memberPartCatalog, quantityTable,
                        out positionSplitGroups, out positionSplitRows);
                }

                // 図番（PDF 文件名）第 5 位是 Z = 特注品：读到的行一律记「特注品」（已有值的行不覆盖）
                ReportSpecialProducts(CmdSpecialProductRule.MarkSpecialProducts(rows, stem), stem, onLog);

                // 特注不是 1 / 特注品 的行：数量 一律清空（切断寸法 有值的保留；写库前统一套用）
                ReportClearedQuantity(ClearQuantityForNonSpecial(rows), onLog);

                int saved = repository.Save(result.DrawingNo, rows);

                summary.SavedFileCount++;
                summary.SavedRowCount += saved;
                summary.VerifiedPassedCount += PartAnalysisService.CountStatus(rows,
                    PartVerifyStatus.Passed);
                summary.VerifiedFailedCount += PartAnalysisService.CountStatus(rows,
                    PartVerifyStatus.Failed);
                summary.Files.Add(new PartAnalysisFileResult(item.FilePath, result.DrawingNo,
                    PartAnalysisFileStatus.Saved, rows.Count, saved, string.Empty));

                PartAnalysisService.ReportLog(onLog, LogKind.Success,
                    string.Format("  登录成功：{0} 条（図番 {1}）", saved, result.DrawingNo));

                if (splitGroups > 0)
                {
                    PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                        "  {0} 参照先拆条：{1} 条部品按「{2}」拆成多条（新增 {3} 行）",
                        PdfCategoryNames.Basic, splitGroups, CmdPartAnalyzer.RemarkReferenceSplitPrefix,
                        splitRows));
                }

                if (positionSplitGroups > 0)
                {
                    PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                        "  {0} 左右拆条：{1} 条框部品按「タイプ名員数表 = 2 件」拆成右 / 左（新增 {2} 行）",
                        PdfCategoryNames.Basic, positionSplitGroups, positionSplitRows));
                }

                if (memberNamed > 0)
                {
                    PartAnalysisService.ReportLog(onLog, LogKind.Info, isBasic
                        ? string.Format("  部材名：{0} 行按「部品名 → 部材部品マスタ（没有时用置换表兜底）」取得",
                            memberNamed)
                        : string.Format("  部材名：{0} 行按「番号 → 圈号 → 零件图 texts」取自 {1}",
                            memberNamed, PartsInfoIndex.FileName));
                }

                PartAnalysisService.LogSampleRows(onLog, rows);
            }
            catch (Exception ex)
            {
                summary.FailedFileCount++;
                summary.Files.Add(new PartAnalysisFileResult(item.FilePath, stem,
                    PartAnalysisFileStatus.Failed, 0, 0, ex.Message));

                PartAnalysisService.ReportLog(onLog, LogKind.Error, "  分析失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 【第 1 步・アッセンブリ図】填「部材名」：用每行的「番号」到该页目录的 <c>parts_info.json</c> 找圈号
        /// （<c>"text": "4"</c> 且 <c>"display": "④4"</c> 的 <c>callouts</c>），
        /// 取该圈号所在零件图（<c>index</c>）的全部 <c>texts</c>，<b>去掉含数字的文字</b>、
        /// <b>去掉「XX部」形式的位置标记</b>，剩下的去重后用 <c>|</c> 连接
        /// （见 <see cref="PartsInfoIndex.ResolveCalloutMemberName(int)"/>）。
        /// 同一页的 <c>parts_info.json</c> 只读一次；读不到时该页的行留空（不报错、不影响入库）。
        /// <para>
        /// <b>部材名置换</b>：这里的赋值走 <see cref="PartBasicInfo.MemberName"/> 的 setter，
        /// 按 <c>connJP1</c> 的 <c>genpin.dbo.T_M_MergeName</c>（<c>MsifDevName</c> → <c>GenpinName</c>）
        /// <b>置换一次</b>：图面上取得的词（<c>鴨居</c> / <c>鴨居|上レール</c>）在这里就变成要登录的词
        /// （<c>上枠</c> / <c>上枠|上レール</c>），之后第 2 / 3 步读回来时<b>不再置换</b>
        /// （<see cref="PartBasicInfo.SetMemberNameFromStore"/>），避免链式规则被换两次。
        /// </para>
        /// </summary>
        /// <param name="onLog">日志输出（置换结果 / 置换表读不到时的提示）。</param>
        /// <returns>填了部材名的行数。</returns>
        private static int ApplyMemberNames(string outputDirectory, string drawingNo, IList<PartBasicInfo> parts,
            Action<LogKind, string> onLog)
        {
            if (parts == null || parts.Count == 0)
            {
                return 0;
            }

            Dictionary<int, PartsInfoIndex> indexes = new Dictionary<int, PartsInfoIndex>();
            int named = 0;
            int replaced = 0;

            foreach (PartBasicInfo part in parts)
            {
                if (part == null || part.Number <= 0)
                {
                    continue;
                }

                PartsInfoIndex index = LoadMemberNameIndex(outputDirectory, drawingNo, part.Page, indexes);

                if (index == null)
                {
                    continue;
                }

                string memberName = index.ResolveCalloutMemberName(part.Number);

                if (memberName.Length == 0)
                {
                    continue;
                }

                part.MemberName = memberName;

                if (!string.Equals(part.MemberName, memberName, StringComparison.Ordinal))
                {
                    replaced++;
                }

                named++;
            }

            ReportMemberNameReplacement(named, replaced, onLog);

            return named;
        }

        /// <summary>
        /// 【第 1 步・基本図】填「部材名」：<b>部品名 → 部材部品マスタ</b>
        /// （<see cref="MemberPartCatalog.ResolveMemberNameForText"/>）。
        ///
        /// <para>
        /// <b>为什么基本図 不用 <see cref="ApplyMemberNames"/> 的圈号</b>：基本図 的部品表「番号」只是表格行号，
        /// 不是图纸上的圈号 —— 拿它去查 <c>parts_info.json</c> 会命中别的圈号，取到整张零件图的全部 texts
        /// （<c>W</c> / <c>H</c> / <c>鴨居|上レール</c> …），所以改为按部品名 查マスタ。
        /// </para>
        ///
        /// <para>
        /// マスタ 里既没有部材名、也没有部品名对应的部品名（例：<c>縦枠_TN</c>）时先留空；
        /// <c>縦枠</c> / <c>縦枠_TN</c> 这种左右通用の総称随后由
        /// <see cref="CmdPartAnalyzer.SplitLeftRightMemberRows"/> 在「タイプ名員数表 = 2 件」时拆成右 / 左两行，
        /// 拆出来的行会带上部材名。
        /// 仍然为空的行写库时统一填「その他」。
        /// </para>
        ///
        /// <para>
        /// <b>置换表的兜底</b>：マスタ 取不到时再看 <see cref="MemberNameReplacementCatalog.Replace"/>，
        /// 置换结果和部品名不同（例：<c>鴨居 → 上枠</c>）就把部品名本身交给
        /// <see cref="PartBasicInfo.MemberName"/> 的 setter，由 setter 按同一张置换表换成显示用部材名。
        /// 这样マスタ 没有、但置换表里有的叫法也不会丢。
        /// </para>
        /// </summary>
        /// <param name="parts">该図番的全部部品明细（可修改其中对象的属性）。</param>
        /// <param name="catalog">部材部品マスタ（<see cref="MemberPartCatalogLoader.LoadFor"/> 的结果；可为 <c>null</c>）。</param>
        /// <param name="onLog">日志输出（置换结果 / 置换表读不到时的提示）。</param>
        /// <returns>填了部材名的行数。</returns>
        private static int ApplyBasicMemberNames(IList<PartBasicInfo> parts, MemberPartCatalog catalog,
            Action<LogKind, string> onLog)
        {
            if (parts == null || parts.Count == 0 || catalog == null || catalog.IsEmpty)
            {
                return 0;
            }

            int named = 0;
            int replaced = 0;

            foreach (PartBasicInfo part in parts)
            {
                if (part == null)
                {
                    continue;
                }

                string memberName = catalog.ResolveMemberNameForText(part.PartName);

                if (memberName.Length == 0)
                {
                    // マスタ里没有的部品名：置换表（鴨居 → 上枠）里有登记时，把部品名交给 setter 置换
                    string replacedPartName = MemberNameReplacementCatalog.Replace(part.PartName);

                    if (!string.Equals(replacedPartName, part.PartName, StringComparison.Ordinal))
                    {
                        memberName = part.PartName;
                    }
                }

                if (memberName.Length == 0)
                {
                    continue;
                }

                part.MemberName = memberName;

                if (!string.Equals(part.MemberName, memberName, StringComparison.Ordinal))
                {
                    replaced++;
                }

                named++;
            }

            ReportMemberNameReplacement(named, replaced, onLog);

            return named;
        }

        /// <summary>
        /// 本次运行是否已经提示过「置换表读不到」（避免每个 PDF 都刷一条警告）。
        /// </summary>
        private static bool _memberNameReplacementWarningLogged;

        /// <summary>
        /// 日志：第 1 步的部材名置换结果 —— <c>connJP1 / T_M_MergeName N 条，命中 M / K 行</c>；
        /// 置换表读不到时只提示一次（<see cref="LogKind.Warning"/>），部材名保持原样继续跑。
        /// </summary>
        private static void ReportMemberNameReplacement(int named, int replaced, Action<LogKind, string> onLog)
        {
            int count = MemberNameReplacementCatalog.Count;

            if (count == 0)
            {
                string error = MemberNameReplacementCatalog.LastError;

                if (error.Length > 0 && !_memberNameReplacementWarningLogged)
                {
                    _memberNameReplacementWarningLogged = true;

                    PartAnalysisService.ReportLog(onLog, LogKind.Warning, string.Format(
                        "  部材名置换：置换表读不到（{0}）→ 部材名保持原样", error));
                }

                return;
            }

            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                "  部材名置换：{0} / {1} 条，命中 {2} / {3} 行",
                MemberNameReplacementCatalog.TargetDescription, count, replaced, named));
        }

        /// <summary>
        /// 读取该页目录的 <c>parts_info.json</c>（第 1 页 <c>&lt;根&gt;\&lt;図番&gt;</c>，
        /// 第 2 页起 <c>&lt;根&gt;\&lt;図番&gt;_P2</c>；目录名可能带「要領図」等分类名，
        /// 按 <see cref="CmdInstructionPartCollector.LocatePageOutputFile"/> 找）；
        /// 同一页只读一次，读不到时缓存 null。
        /// </summary>
        private static PartsInfoIndex LoadMemberNameIndex(string outputDirectory, string drawingNo, int page,
            Dictionary<int, PartsInfoIndex> cache)
        {
            PartsInfoIndex cached;

            if (cache.TryGetValue(page, out cached))
            {
                return cached;
            }

            int pageNumber = page <= 1 ? 1 : page;
            string path = CmdInstructionPartCollector.LocatePageOutputFile(outputDirectory, drawingNo,
                pageNumber, PartsInfoIndex.FileName);

            if (string.IsNullOrEmpty(path))
            {
                cache[page] = null;

                return null;
            }

            PartsInfoIndex index = PartsInfoIndex.Load(path);

            if (index != null && !string.IsNullOrEmpty(index.LoadError))
            {
                index = null;
            }

            cache[page] = index;

            return index;
        }

        /// <summary>
        /// 第 2 步「圈号拆分」（旧称「阶段 A2」）：按圈号（<c>parts_info.json</c> 的 <c>callouts</c>）
        /// 把アッセンブリ図 的部品行按位置分割。
        ///
        /// 只处理「参照元 = アッセンブリ図」的行（<see cref="CmdCalloutPartSplitter.IsAssemblyRow"/>）：
        /// 用行上的「番号」找 <c>text</c> / <c>display</c> 自洽的圈号，圈号必须出现在 <b>index 不同</b>、
        /// <b>texts 互为包含</b>的零件图里，才按坐标定方向（左右 / 上下）把方向加到部品名前并拆成多条。
        /// 有变化时整张覆盖写回（<see cref="PartBasicInfoRepository.Save"/> 先删后插，必须提交全部行）。
        /// </summary>
        private static void SplitAssemblyParts(IList<PdfClassification> targets, string outputDirectory,
            PartBasicInfoRepository repository, PartAnalysisSummary summary, Action<LogKind, string> onLog)
        {
            List<string> drawingNumbers = GetAssemblyDrawingNumbers(targets, outputDirectory);

            if (drawingNumbers.Count == 0)
            {
                return;
            }

            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Empty);
            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                "{0}按 {1} 的圈号（callouts）把「{2}」的部品行按位置分割（{3} 个図番）",
                CmdAnalysisSteps.CalloutSplitStep.LogHeader,
                PartsInfoIndex.FileName, PdfCategoryNames.Assembly, drawingNumbers.Count));

            CmdCalloutPartSplitter splitter = new CmdCalloutPartSplitter();
            int processed = 0;

            foreach (string drawingNo in drawingNumbers)
            {
                if (string.IsNullOrWhiteSpace(drawingNo))
                {
                    continue;
                }

                try
                {
                    List<PartBasicInfo> existing = new List<PartBasicInfo>(repository.Query(drawingNo));

                    if (existing.Count == 0)
                    {
                        continue;
                    }

                    CmdCalloutSplitResult result = splitter.Split(outputDirectory, drawingNo, existing);

                    if (result.SplitGroupCount == 0 && result.BlockedCount == 0)
                    {
                        continue;
                    }

                    foreach (string note in result.Notes)
                    {
                        PartAnalysisService.ReportLog(onLog, LogKind.Info, "  " + note);
                    }

                    if (result.SplitGroupCount == 0)
                    {
                        continue;
                    }

                    // 図番（PDF 文件名）第 5 位是 Z = 特注品：整张表里没有「特注」的行一律记「特注品」
                    ReportSpecialProducts(CmdSpecialProductRule.MarkSpecialProducts(result.Rows, drawingNo),
                        drawingNo, onLog);

                    // 特注不是 1 / 特注品 的行：数量 一律清空（切断寸法 有值的保留；保存整张表前统一套用）
                    ReportClearedQuantity(ClearQuantityForNonSpecial(result.Rows), onLog);

                    repository.Save(drawingNo, result.Rows);

                    processed++;
                    summary.SplitDrawingCount = processed;
                    summary.SplitGroupCount += result.SplitGroupCount;
                    summary.SplitRowCount += result.AddedRowCount;

                    PartAnalysisService.ReportLog(onLog, LogKind.Success, string.Format(
                        "  按位置分割：{0} 条部品（図番 {1}，该図番合计 {2} 行）",
                        result.SplitGroupCount, drawingNo, result.Rows.Count));
                }
                catch (Exception ex)
                {
                    PartAnalysisService.ReportLog(onLog, LogKind.Error,
                        "  按位置分割失败（図番 " + drawingNo + "）：" + ex.Message);
                }
            }

            if (processed == 0)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Info, "  没有需要按位置分割的部品");
            }
        }

        /// <summary>
        /// 第 2 步「圈号拆分」的対象図番：<c>classify\PdfInfoList.txt</c> 里「图面分类 = アッセンブリ図」的记录，
        /// 再补上一览里的「アッセンブリ図」——清单不存在时靠后者，清单的「図番号」与 PDF 文件名不一致时
        /// 数据库里的図番（= 文件名去扩展名）也能被覆盖到。
        /// </summary>
        private static List<string> GetAssemblyDrawingNumbers(IList<PdfClassification> targets,
            string outputDirectory)
        {
            List<string> numbers = PdfClassifier.ReadDrawingNumbers(outputDirectory, PdfCategory.Assembly);

            if (targets == null)
            {
                return numbers;
            }

            foreach (PdfClassification item in targets)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Stem))
                {
                    continue;
                }

                if (!numbers.Contains(item.Stem))
                {
                    numbers.Add(item.Stem);
                }
            }

            return numbers;
        }

        /// <summary>
        /// 第 3 步「要領図部品追加」（旧称「阶段 B」）：按要領図清单把要領図的部品登录到アッセンブリ図 名下。
        ///
        /// 每个アッセンブリ図：
        /// <list type="number">
        ///   <item>先取该図番已有的明细，去掉上一次本步骤写入的行（来源表格 = 02_要領図_部品機能情報.csv）；</item>
        ///   <item>由 <see cref="CmdInstructionPartCollector"/> 收集新品種命中的行（番号接在已有行之后）；
        ///         番号不同即不会命中唯一索引（図番 + 页码 + 番号 + 部品コード）；</item>
        ///   <item>合并后一次写库（<see cref="PartBasicInfoRepository.Save"/> 会先清空该図番再插入，
        ///         所以必须把已有行一起提交，否则会把 01_アッセンブリ図_部品機能情報.csv 的明细冲掉）。</item>
        ///   <item>部品名与已有的「アッセンブリ図」行<b>相同</b>时，用装配图行的「区分」/「番号」覆盖要領図行，
        ///         并把那条装配图行删掉（<see cref="MergeInstructionWithAssembly"/>）——
        ///         番号保留的是装配图的编号，删掉的行不会把番号带走。</item>
        ///   <item>合并后「区分」还是空着的行（名字带位置前缀、对不上装配图行），
        ///         用同一个部品 / 同一个部材 的区分补上（<see cref="FillMissingFrameKind"/>）。</item>
        /// </list>
        /// 找不到 01 / 02 文件时只记日志，不影响上面已登录的数据。
        /// </summary>
        private static void CollectInstructionParts(IList<PdfClassification> targets, string outputDirectory,
            PartBasicInfoRepository repository, PartAnalysisSummary summary, Action<LogKind, string> onLog)
        {
            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Empty);
            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                "{0}{1} → 各要領図的 {2}，把品種命中装配图品種的部品（含没有品種的共通部品）挂到「{3}」上",
                CmdAnalysisSteps.YoryoAppendStep.LogHeader,
                CmdInstructionPartCollector.YoryoListFileName,
                CmdInstructionPartCollector.YoryoPartFileName, PdfCategoryNames.Assembly));

            CmdInstructionPartCollector collector = new CmdInstructionPartCollector();
            int processed = 0;

            foreach (PdfClassification item in targets)
            {
                if (item == null)
                {
                    continue;
                }

                string drawingNo = item.Stem;

                try
                {
                    List<PartBasicInfo> existing = new List<PartBasicInfo>(repository.Query(drawingNo));

                    // 上一次【CMD 分析】追加过的要領図部品先剔掉，保证重复执行不产生重复行
                    int removed = existing.RemoveAll(IsInstructionRow);
                    int startNumber = NextNumber(existing);

                    CmdInstructionPartResult result = collector.Collect(item, outputDirectory, startNumber);

                    foreach (string note in result.Notes)
                    {
                        PartAnalysisService.ReportLog(onLog, LogKind.Info, "  " + note);
                    }

                    summary.InstructionMissingFileCount += result.MissingFileCount;

                    if (result.Parts.Count == 0 && removed == 0)
                    {
                        continue;
                    }

                    List<PartBasicInfo> merged = new List<PartBasicInfo>(existing);
                    merged.AddRange(result.Parts);

                    // 部品名与「アッセンブリ図」行相同时：区分 取装配图行的，装配图那条删掉（同部品只留要領図 一条）
                    MergeInstructionWithAssembly(merged, drawingNo, onLog);

                    // 名字带位置前缀（右 / 左）等理由对不上、区分 还空着的行：用同一个部品的区分补上
                    ReportFilledFrameKind(FillMissingFrameKind(merged, drawingNo, onLog), onLog);

                    // 図番（PDF 文件名）第 5 位是 Z = 特注品：合并后的整张表里没有「特注」的行一律记「特注品」
                    ReportSpecialProducts(CmdSpecialProductRule.MarkSpecialProducts(merged, drawingNo),
                        drawingNo, onLog);

                    // 特注不是 1 / 特注品 的行：数量 一律清空（切断寸法 有值的保留；保存整张表前统一套用）
                    ReportClearedQuantity(ClearQuantityForNonSpecial(merged), onLog);

                    repository.Save(drawingNo, merged);

                    processed++;
                    summary.InstructionDrawingCount = processed;
                    summary.InstructionFileCount += result.YoryoPartFileCount;
                    summary.InstructionRowCount += result.Parts.Count;

                    string sharedText = result.SharedRowCount > 0
                        ? "，其中无品種（共通）" + result.SharedRowCount + " 条"
                        : string.Empty;

                    PartAnalysisService.ReportLog(onLog, LogKind.Success, string.Format(
                        "  要領図部品登录：{0} 条（図番 {1}，该図番合计 {2} 行）{3}",
                        result.Parts.Count, drawingNo, merged.Count, sharedText));
                }
                catch (Exception ex)
                {
                    summary.FailedFileCount++;

                    PartAnalysisService.ReportLog(onLog, LogKind.Error,
                        "  要領図部品登录失败（図番 " + drawingNo + "）：" + ex.Message);
                }
            }

            if (processed == 0)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Info, "  没有需要追加的要領図部品");
            }
        }

        /// <summary>
        /// 第 4 步「特注品.json 部品追加」：读 <c>classify\PdfInfoList.txt</c> 里
        /// 「图面分类 = アッセンブリ図」的<b>品種</b>（<b>以清单「品種」列为准</b>：这一格为空 = 没有品種、
        /// 该図番跳过；只有老清单连「品種」列都没有时才用「分类依据」），把<b>最前面那步生成的
        /// <c>AiAppData\&lt;文件名&gt;\特注品.csv</c></b>（Excel 部品表的 CSV 版，
        /// <see cref="CmdTzPartCollector.LoadCsvEntries"/>）中命中该装配图的明细挂到该装配图名下
        /// —— <b>不再解析 Excel、也不再读 <c>classify\特注品.json</c></b>
        /// （一个 CSV 都没有时才退回读 特注品.json，并记一条警告）。
        /// <para>
        /// <b>命中判定</b>（<see cref="CmdTzPartCollector.Collect"/>）：明细带 <c>開発番号</c>
        /// （Excel 部品表的「開発番号」列）时，用 開発番号 去匹配<b>アッセンブリ図 的 PDF 名</b>
        /// （PDF 名の先頭一致：<c>I400/I402</c> は 2 つの開発番号 = どちらかと一致すれば命中）；
        /// 開発番号 がない明细は従来どおり「品種」で突き合わせる。
        /// 「品種」が空の図でも、開発番号 が PDF 名と一致する明细があれば追加する。
        /// </para>
        ///
        /// 每个アッセンブリ図：先去掉上一次本步骤写入的行（来源标识 = 特注品.json，升级前的旧行是
        /// 旧值 tz.json，一并算），按品種重新收集，
        /// 与已有行合并后一次写库（<see cref="PartBasicInfoRepository.Save"/> 会先清空该図番再插入，
        /// 所以必须把已有行一起提交，否则会把第 1 / 3 步的明细冲掉）。
        /// 合并后为空（该図番只有上次的 特注品.json 行、这次一条都不再命中）时改用
        /// <see cref="PartBasicInfoRepository.ReplaceByDrawing"/> 把该図番清空 ——
        /// <see cref="PartBasicInfoRepository.Save"/> 收到空表会直接返回，不清库。
        /// </summary>
        private static void AppendTzParts(IList<PdfClassification> targets, string outputDirectory,
            PartBasicInfoRepository repository, PartAnalysisSummary summary, Action<LogKind, string> onLog)
        {
            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Empty);
            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                "{0}读 {1}（图面分类 = 「{2}」的记录，取「品種」列；老清单退回「分类依据」）→ 最前面生成的 {3} 中" +
                "命中的明细挂到「{2}」上（明细带「開発番号」时按 開発番号 ↔ PDF 名先頭一致，不带时按「品種」；不再解析 Excel）",
                CmdAnalysisSteps.TzAppendStep.LogHeader, CmdTzPartCollector.PdfInfoListFileName,
                PdfCategoryNames.Assembly, CmdSpecialProductCsvExporter.CsvFileName));

            List<string> notes = new List<string>();
            Dictionary<string, string> kindTexts =
                CmdTzPartCollector.ReadAssemblyKindTexts(outputDirectory, notes);

            foreach (string note in notes)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Warning, "  " + note);
            }

            notes.Clear();

            int csvFileCount;
            List<CmdTzEntry> entries =
                CmdTzPartCollector.LoadCsvEntries(outputDirectory, notes, out csvFileCount);
            string sourceName = CmdSpecialProductCsvExporter.CsvFileName;
            int sourceFileCount = csvFileCount;

            if (entries.Count == 0)
            {
                // 没有 特注品.csv（例如只单步跑第 4 步、最前面那步没跑）：退回 classify\特注品.json
                List<string> legacyNotes = new List<string>();
                List<CmdTzEntry> legacy = CmdTzPartCollector.LoadEntries(outputDirectory, legacyNotes);

                if (legacy.Count > 0)
                {
                    entries = legacy;
                    sourceName = CmdTzPartCollector.FileName;
                    sourceFileCount = 1;
                    notes.Clear();
                    notes.Add(string.Format("没有 {0}，改用 {1}\\{2}（建议先跑最前面的「{3}」）",
                        CmdSpecialProductCsvExporter.CsvFileName, CmdTzPartCollector.ClassifyFolderName,
                        CmdTzPartCollector.FileName, CmdAnalysisSteps.SpecialProductCsvName));
                }
            }

            foreach (string note in notes)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Warning, "  " + note);
            }

            if (entries.Count == 0)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Warning,
                    "  没有读到明细，跳过 " + CmdAnalysisSteps.TzAppendStep.Label);

                return;
            }

            summary.TzEntryCount = entries.Count;

            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                "  {0}：{1} 个文件 / {2} 条明细；清单里「{3}」的品種 {4} 条",
                sourceName, sourceFileCount, entries.Count, PdfCategoryNames.Assembly, kindTexts.Count));

            CmdTzPartCollector collector = new CmdTzPartCollector();
            // 读 特注品.json 时把它的路径写进「来源表格文件」（读 CSV 时每行用自己那个 CSV 的路径）
            string fallbackSourcePath = string.Equals(sourceName, CmdTzPartCollector.FileName,
                StringComparison.Ordinal)
                ? CmdTzPartCollector.GetFilePath(outputDirectory)
                : string.Empty;
            int processed = 0;

            foreach (PdfClassification item in targets)
            {
                if (item == null)
                {
                    continue;
                }

                string drawingNo = item.Stem;

                try
                {
                    // 品種来自 PdfInfoList.txt 的「品種」列（只有清单里没有这一列的老清单才退回「分类依据」）；
                    // 清单里没有该図番时退回一览的 Kind（它本身已带同样的退回规则）
                    string kindText = FindKindText(kindTexts, drawingNo, item.Kind);

                    if (string.IsNullOrWhiteSpace(kindText))
                    {
                        // 品種 が空でも、明細に「開発番号 = PDF 名の先頭」と一致するものがあれば追加する
                        // （開発番号 がある明細は品種 ではなく PDF 名で突き合わせる）
                        if (!CmdTzPartCollector.HasMatchingDevelopmentNumber(entries, drawingNo))
                        {
                            PartAnalysisService.ReportLog(onLog, LogKind.Warning, string.Format(
                                "  図番 {0}：没有品種（清单里不是「{1}」，或「品種」列是空的？），跳过", drawingNo,
                                PdfCategoryNames.Assembly));

                            continue;
                        }

                        kindText = string.Empty;
                    }

                    List<PartBasicInfo> existing = new List<PartBasicInfo>(repository.Query(drawingNo));

                    // 去掉上一次本步骤写入的行，重新按品種收集（番号接在剩余行之后）
                    int removed = existing.RemoveAll(IsTzRow);
                    int startNumber = NextNumber(existing);

                    CmdTzPartResult result = collector.Collect(drawingNo, kindText, fallbackSourcePath,
                        item.FilePath, entries, startNumber);

                    foreach (string note in result.Notes)
                    {
                        PartAnalysisService.ReportLog(onLog, LogKind.Info, "  " + note);
                    }

                    if (result.Parts.Count == 0 && removed == 0)
                    {
                        continue;
                    }

                    List<PartBasicInfo> merged = new List<PartBasicInfo>(existing);
                    merged.AddRange(result.Parts);

                    // 特注不是 1 / 特注品 的行：数量 一律清空（切断寸法 有值的保留；保存整张表前统一套用；
                    // 特注品.json 的行特注 = 1、図番 第 5 位是 Z 的行特注 = 特注品，都不受影响）
                    ReportClearedQuantity(ClearQuantityForNonSpecial(merged), onLog);

                    if (merged.Count == 0)
                    {
                        // 该図番原本只有上一次本步写入的 特注品.json 行，这次一条都不再命中：
                        // Save 收到空表会直接返回（不清库），所以这里用 ReplaceByDrawing 把该図番清空。
                        repository.ReplaceByDrawing(drawingNo, merged);
                    }
                    else
                    {
                        repository.Save(drawingNo, merged);
                    }

                    processed++;
                    summary.TzDrawingCount = processed;
                    summary.TzRowCount += result.Parts.Count;

                    PartAnalysisService.ReportLog(onLog, LogKind.Success, string.Format(
                        "  {0} 部品登录：{1} 条（図番 {2}；该図番合计 {3} 行{4}）",
                        sourceName, result.Parts.Count, drawingNo, merged.Count,
                        removed > 0 ? string.Format("，已剔除上次 特注品.json 行 {0} 条", removed) : string.Empty));
                }
                catch (Exception ex)
                {
                    summary.FailedFileCount++;

                    PartAnalysisService.ReportLog(onLog, LogKind.Error,
                        "  " + sourceName + " 部品登录失败（図番 " + drawingNo + "）：" + ex.Message);
                }
            }

            if (processed == 0)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Info,
                    "  没有需要追加的 " + sourceName + " 部品");
            }
        }

        /// <summary>
        /// 第 6 步「使い分け自動設定」：同一図番内「<b>部品名</b> / 区分 / 参照元 / 部品コード /
        /// H下限 / H上限 / W下限 / W上限」全部相同的 2 行以上 = 同一个部品的多条，
        /// 按「部品コード」去 SQL Server 的 <c>[genpin].[dbo].[T_M_PartsMaster]</c>
        /// 查 <c>[ShapeNumber]</c>（形材番号）相同的行，把 <c>[BranchNumber]</c>
        /// 「使い分け」的值按顺序填到这些行上。
        ///
        /// <para>规则：</para>
        /// <list type="bullet">
        ///   <item>组内行按「页码 → 番号」排序，依次取部品マスタ表里该部品コード 的值（见下面第 4 条）；</item>
        ///   <item>找到的值比行数少时，多出来的行保持原样（不写空值）；</item>
        ///   <item>该行已经有「使い分け」（手工填过）时不覆盖，重复执行不会改掉人工数据；</item>
        ///   <item><b>逐行核对部品コード</b>：填值前把这一行<b>记录在库里的部品コード</b>和表里那条明细
        ///         记录的 <c>[ShapeNumber]</c> 再比一次（<see cref="CmdUsageKindCollector.PartCodeMatches"/>，
        ///         <c>□ / △ / ○ …</c> 按通配处理：一个符号 = <b>任意 1～2 个字符</b>）—— 对不上的行<b>不填</b>，
        ///         记警告后跳过，绝不会把别的部品コード 的「使い分け」写进来；</item>
        ///   <item><b>「部品名」也参与分组</b>：按位置拆开的行（<c>右縦枠上部スペーサー</c> /
        ///         <c>左縦枠上部スペーサー</c>）部品名不同 → 不属于同一个组，不会因为部品コード
        ///         相同就被填 使い分け；</item>
        ///   <item>8 个字段（部品名 + 上面 7 个）相同但只有 1 行时不算「两条数据都一样」，不处理。</item>
        /// </list>
        /// <para>
        /// 这一步<b>不建行、不删行</b>，只改「使い分け」一列（<see cref="PartBasicInfoRepository.UpdateUsageKinds"/>），
        /// 所以第 1 / 2 / 3 / 4 / 5 步写入的内容不会被冲掉。
        /// </para>
        /// <para>
        /// <b>执行顺序在第 5 步 部品コード正規化 之后</b>：这时部品コード 已经统一成
        /// <c>MEA□429</c> 这种写法（和 <c>[ShapeNumber]</c> 的写法一致），查表最准；
        /// 正規化时撞键被跳过的行保持原样，这里按原写法照样能查（符号按通配处理）。
        /// 「重複チェック」本身在第 5 步做（撞键的行不写），所以本步看到的部品コード 都是唯一的。
        /// </para>
        /// <para>
        /// 数据库连不上时（网络 / SQL Server 停机 / 没有权限）会退回读旧的 <c>hiroidashiData</c>
        /// 拾い出し表 xlsx，日志里会写明原因 —— 见 <see cref="CmdUsageKindCollector"/>。
        /// </para>
        /// </summary>
        private static void AssignUsageKinds(IList<PdfClassification> targets, string outputDirectory,
            PartBasicInfoRepository repository, PartAnalysisSummary summary, Action<LogKind, string> onLog)
        {
            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Empty);
            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                "{0}同一図番内「部品名 / 区分 / 参照元 / 部品コード / H下限 / H上限 / W下限 / W上限」全同的 2 行以上 " +
                "→ 按部品コード查 {1} 的 [ShapeNumber] → 逐行核对部品コード 后填入「使い分け」（[BranchNumber]）",
                CmdAnalysisSteps.UsageKindStep.LogHeader, CmdUsageKindCollector.PartsMasterTableName));

            List<string> notes = new List<string>();
            CmdUsageKindIndex index = CmdUsageKindCollector.LoadIndex(outputDirectory, notes);

            foreach (string note in notes)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Warning, "  " + note);
            }

            if (index.EntryCount == 0)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Warning, string.Format(
                    "  {0} 表里没读到「ShapeNumber → BranchNumber」的明细，旧的 hiroidashiData 文件夹也没有，跳过 {1}",
                    CmdUsageKindCollector.PartsMasterTableName, CmdAnalysisSteps.UsageKindStep.Label));

                return;
            }

            PartAnalysisService.ReportLog(onLog, LogKind.Info, "  数据来源：" + index.SourceDescription);
            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                "  读到明细 {0} 条（[ShapeNumber] → [BranchNumber]）", index.EntryCount));

            foreach (PdfClassification item in targets)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Stem))
                {
                    continue;
                }

                string drawingNo = item.Stem.Trim();

                try
                {
                    AssignUsageKindsForDrawing(drawingNo, repository, index, summary, onLog);
                }
                catch (Exception ex)
                {
                    summary.FailedFileCount++;

                    PartAnalysisService.ReportLog(onLog, LogKind.Error,
                        "  使い分け设定失败（図番 " + drawingNo + "）：" + ex.Message);
                }
            }

            if (summary.UsageKindGroupCount == 0 && summary.UsageKindMissGroupCount == 0)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Info,
                    "  没有需要设置使い分け的多行（没有「部品名 + 7 个字段」全同的 2 行以上）");
            }
        }

        /// <summary>
        /// 一个図番的第 6 步：读该図番的行 → 按「部品名 + 7 个字段」分组
        /// → 组内<b>逐行核对部品コード 后</b>填「使い分け」→ 只更新这一列。
        /// </summary>
        private static void AssignUsageKindsForDrawing(string drawingNo, PartBasicInfoRepository repository,
            CmdUsageKindIndex index, PartAnalysisSummary summary, Action<LogKind, string> onLog)
        {
            List<PartBasicInfo> parts = new List<PartBasicInfo>(repository.Query(drawingNo));

            if (parts.Count == 0)
            {
                return;
            }

            List<UsageKindGroup> groups = BuildUsageKindGroups(parts);

            if (groups.Count == 0)
            {
                return;
            }

            List<PartBasicInfo> updates = new List<PartBasicInfo>();
            int matchedGroups = 0;

            foreach (UsageKindGroup group in groups)
            {
                // 表里该部品コード 的明细：每条都带着它自己记录的 部品コード / 来源（表名 / 文件名） / 行序号，
                // 下面填值前要逐行核对（不是只按顺序硬填）
                List<CmdUsageKindEntry> entries = index.FindEntries(group.PartCode);

                if (entries.Count == 0)
                {
                    summary.UsageKindMissGroupCount++;

                    PartAnalysisService.ReportLog(onLog, LogKind.Warning, string.Format(
                        "  {0}：{1} 行（部品名 {2} / 部品コード {3}）在 {4} 里找不到，跳过",
                        drawingNo, group.Parts.Count, group.PartName, group.PartCode,
                        CmdUsageKindCollector.PartsMasterTableName));

                    continue;
                }

                List<string> assigned = new List<string>();
                int mismatchCount = 0;

                for (int position = 0; position < group.Parts.Count && position < entries.Count; position++)
                {
                    PartBasicInfo part = group.Parts[position];
                    CmdUsageKindEntry entry = entries[position];

                    if (!string.IsNullOrWhiteSpace(part.UsageKind))
                    {
                        // 已经有值（手工填过 / 上次已填）：不覆盖（这一条明细仍按位置算用掉了）
                        continue;
                    }

                    // 填值前逐行核对：这一行「记录在库里的部品コード」必须和表里这条明细记录的
                    // [ShapeNumber] 一致（□ / △ / ○ … 按通配，一个符号 = 任意 1～2 个字符，MEA□429 = MEACC429）；
                    // 对不上就不填
                    if (!CmdUsageKindCollector.PartCodeMatches(part.PartCode, entry.PartCode))
                    {
                        mismatchCount++;

                        PartAnalysisService.ReportLog(onLog, LogKind.Warning, string.Format(
                            "  {0}：番号 {1} 的部品コード「{2}」与 {3} 第 {4} 行的「{5}」对不上，" +
                            "这一行不填 使い分け",
                            drawingNo, part.Number, part.PartCode, entry.FileName, entry.RowNumber,
                            entry.PartCode));

                        continue;
                    }

                    part.UsageKind = entry.UsageKind;
                    updates.Add(part);
                    assigned.Add(part.PartName + "→" + entry.UsageKind);
                }

                matchedGroups++;

                PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                    "  {0}：{1} 行（部品名 {2} / 部品コード {3}）← 使い分け {4}（命中明细 {5} 条{6}）",
                    drawingNo, group.Parts.Count, group.PartName, group.PartCode,
                    assigned.Count == 0 ? "（都已有值，不改）" : string.Join(" / ", assigned.ToArray()),
                    entries.Count,
                    mismatchCount == 0 ? string.Empty : "，部品コード 不一致 " + mismatchCount + " 行"));
            }

            if (matchedGroups == 0)
            {
                return;
            }

            summary.UsageKindGroupCount += matchedGroups;
            summary.UsageKindDrawingCount++;

            int written = repository.UpdateUsageKinds(drawingNo, updates);

            summary.UsageKindRowCount += written;

            PartAnalysisService.ReportLog(onLog, LogKind.Success, string.Format(
                "  使い分け登录：{0} 行（図番 {1}，命中 {2} 组）", written, drawingNo, matchedGroups));
        }

        /// <summary>
        /// 按「部品名 / 区分 / 参照元 / 部品コード / H下限 / H上限 / W下限 / W上限」分组，
        /// 只返回 2 行以上的组（顺序 = 首次出现的顺序 = 页码 → 番号）。
        /// 空值与空值视为相同（区分 / H・W 上下限 经常是空）。
        /// <para>
        /// <b>部品名也是「同一个部品」的判定条件</b>：<c>右縦枠上部スペーサー</c> 与
        /// <c>左縦枠上部スペーサー</c> 这种按位置拆开的行部品名不同，<b>不属于同一组</b>，
        /// 所以即使部品コード 相同也不会被自动填 使い分け。
        /// </para>
        /// </summary>
        private static List<UsageKindGroup> BuildUsageKindGroups(IList<PartBasicInfo> parts)
        {
            List<UsageKindGroup> ordered = new List<UsageKindGroup>();
            Dictionary<string, UsageKindGroup> map =
                new Dictionary<string, UsageKindGroup>(StringComparer.Ordinal);

            foreach (PartBasicInfo part in parts)
            {
                if (part == null)
                {
                    continue;
                }

                string key = BuildUsageKindGroupKey(part);
                UsageKindGroup group;

                if (!map.TryGetValue(key, out group))
                {
                    group = new UsageKindGroup(part.PartName, part.PartCode);
                    map[key] = group;
                    ordered.Add(group);
                }

                group.Parts.Add(part);
            }

            List<UsageKindGroup> result = new List<UsageKindGroup>();

            foreach (UsageKindGroup group in ordered)
            {
                if (group.Parts.Count >= 2)
                {
                    result.Add(group);
                }
            }

            return result;
        }

        /// <summary>
        /// 8 个字段拼成分组键（<b>部品名</b> + 区分 / 参照元 / 部品コード / H下限 / H上限 / W下限 / W上限；
        /// 空 = 空，不去区分大小写，与画面显示一致）。
        /// <para>
        /// <b>部品名按原样比较</b>（只去首尾空白）：<c>右縦枠上部スペーサー</c> 与
        /// <c>左縦枠上部スペーサー</c> 是<b>不同</b>的键，各自成组 → 不会互相套用 使い分け。
        /// </para>
        /// </summary>
        private static string BuildUsageKindGroupKey(PartBasicInfo part)
        {
            return string.Join("\u0001", new string[]
            {
                NormalizeKey(part.PartName), NormalizeKey(part.FrameKind), NormalizeKey(part.SourceTag),
                NormalizeKey(part.PartCode),
                NormalizeKey(part.HeightMin), NormalizeKey(part.HeightMax),
                NormalizeKey(part.WidthMin), NormalizeKey(part.WidthMax)
            });
        }

        /// <summary>分组键用的规整：只去首尾空白，其余原样（全角 / 半角不同就算不同的组）。</summary>
        private static string NormalizeKey(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
        }

        /// <summary>
        /// 是否为第 4 步写入的行（「数据来源」= <see cref="PartSourceKind.CmdTz"/> = <c>CMD分析・特注品.json</c>；
        /// 升级前的行是旧值 <see cref="PartSourceKind.LegacyCmdTz"/> = <c>CMD分析・tz.json</c>，
        /// 两个都算，保证改名后重跑第 4 步照样先剔旧行、不产生重复）。
        /// 「参照元」现在写的是该行的図番，所以这里看「数据来源」；
        /// 老数据没有「数据来源」时退回看「参照元」（升级前的老行可能还是旧简称 <c>tz.json</c>）。
        /// </summary>
        private static bool IsTzRow(PartBasicInfo part)
        {
            if (part == null)
            {
                return false;
            }

            if (string.Equals(part.SourceKind, PartSourceKind.CmdTz, StringComparison.Ordinal) ||
                string.Equals(part.SourceKind, PartSourceKind.LegacyCmdTz, StringComparison.Ordinal))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(part.SourceKind))
            {
                return false;
            }

            return string.Equals(part.SourceTag, PartSourceTag.CmdTz, StringComparison.Ordinal) ||
                string.Equals(part.SourceTag, PartSourceTag.LegacyCmdTz, StringComparison.Ordinal);
        }

        /// <summary>
        /// 优先用清单里的品種（<c>PdfInfoList.txt</c> 的「品種」列，老清单为「分类依据」）；
        /// 清单里没有该図番时退回一览的品種（<see cref="PdfClassification.Kind"/>）。
        /// </summary>
        private static string FindKindText(Dictionary<string, string> kindTexts, string drawingNo,
            string fallback)
        {
            string kindText;

            if (kindTexts != null && drawingNo != null &&
                kindTexts.TryGetValue(drawingNo, out kindText) && !string.IsNullOrWhiteSpace(kindText))
            {
                return kindText;
            }

            return fallback ?? string.Empty;
        }

        /// <summary>是否为追加步骤写入的行（来源表格是 02_要領図_部品機能情報.csv / 旧名 LT_STEP2.csv）。</summary>
        private static bool IsInstructionRow(PartBasicInfo part)
        {
            return part != null && CmdInstructionPartCollector.IsYoryoPartFile(part.SourceFile);
        }

        /// <summary>
        /// 【CMD 分析】写库前统一套用规则：<b>「特注」既不是 1 也不是「特注品」的行，
        /// 「数量」一律清空</b>
        /// （<see cref="PartBasicInfo.ClearQuantityUnlessSpecial"/>）。
        /// <para>
        /// <b>「切断寸法」不清空</b>：CSV 里有值（不是「-」这类占位符）的行原样保留，
        /// 部品基本情報一覧 里也能看到切断寸法（没有值的行读 CSV 时已转成空，
        /// 见 <see cref="CmdPartAnalyzer"/>）。
        /// </para>
        /// 「特注品」= 図番 第 5 位是 Z 的 PDF 读到的行（<see cref="CmdSpecialProductRule"/>）。
        /// 返回被清空「数量」的行数。
        /// </summary>
        private static int ClearQuantityForNonSpecial(IList<PartBasicInfo> parts)
        {
            if (parts == null)
            {
                return 0;
            }

            int cleared = 0;

            foreach (PartBasicInfo part in parts)
            {
                if (part != null && part.ClearQuantityUnlessSpecial())
                {
                    cleared++;
                }
            }

            return cleared;
        }

        /// <summary>把 <see cref="ClearQuantityForNonSpecial"/> 清空的行数写进日志（0 行不写）。</summary>
        private static void ReportClearedQuantity(int cleared, Action<LogKind, string> onLog)
        {
            if (cleared <= 0)
            {
                return;
            }

            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                "  「特注」不是 1 / 特注品 的行：数量 已清空 {0} 行（切断寸法 有值的保留）", cleared));
        }

        /// <summary>
        /// 把「特注品」标记的行数写进日志（0 行不写）。
        /// 只有図番 第 5 位是 Z 时才会标记（<see cref="CmdSpecialProductRule.MarkSpecialProducts"/>），
        /// 其余図番 的日志与以前完全一样。
        /// </summary>
        private static void ReportSpecialProducts(int marked, string drawingNo, Action<LogKind, string> onLog)
        {
            if (marked <= 0)
            {
                return;
            }

            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                "  図番 {0} 的第 {1} 位是 {2} → 记「{3}」{4} 行（数量 / 切断寸法 保留）",
                drawingNo, CmdSpecialProductRule.DrawingNoPosition, CmdSpecialProductRule.DrawingNoMark,
                CmdSpecialProductRule.SpecialProductMark, marked));
        }

        /// <summary>
        /// 第 3 步写库前：把「要領図」行与「アッセンブリ図」行里<b>部品名相同</b>的合掉 ——
        /// 用该装配图行的「区分」覆盖要領図行（<see cref="PartBasicInfo.OverrideFrameKind"/>）、
        /// <b>「番号」也由要領図行接手</b>（<see cref="PartBasicInfo.OverrideNumber"/>），
        /// 「基本寸法」「切断寸法」也从装配图行补给要領図行（<see cref="PartBasicInfo.FillSizesIfEmpty"/>；
        /// 要領図 的 02 CSV 不读这两列），
        /// 然后把装配图行从整张表里删掉（只在本図番的明细里操作）。
        /// <para>
        /// 匹配规则：部品名按 <see cref="NormalizePartName"/> 规整后完全相同
        /// （忽略全部空白、全角 / 半角、英文大小写）。同一个要領図行对上多条装配图行时，
        /// <b>第一条</b>的区分 / 番号用于覆盖，其余同名行也一并删除（同一部品只留要領図 这一条）。
        /// 一条明细只有一个「番号」，所以第二条以后的番号保留不了，日志里会写「番号 N 未保留」。
        /// </para>
        /// </summary>
        /// <returns>删除的装配图行数（0 = 没有可合并的行）。</returns>
        private static int MergeInstructionWithAssembly(List<PartBasicInfo> merged, string drawingNo,
            Action<LogKind, string> onLog)
        {
            if (merged == null || merged.Count == 0)
            {
                return 0;
            }

            List<PartBasicInfo> instructionRows = merged.FindAll(IsInstructionRow);

            if (instructionRows.Count == 0)
            {
                return 0;
            }

            List<PartBasicInfo> assemblyRows = merged.FindAll(CmdCalloutPartSplitter.IsAssemblyRow);

            if (assemblyRows.Count == 0)
            {
                return 0;
            }

            HashSet<PartBasicInfo> removed = new HashSet<PartBasicInfo>();
            int removedCount = 0;

            foreach (PartBasicInfo instruction in instructionRows)
            {
                string name = NormalizePartName(instruction.PartName);

                if (name.Length == 0)
                {
                    continue;
                }

                PartBasicInfo source = null;

                // 覆盖之后 instruction.Number 会变成装配图的番号 → 日志里要用原来的要領図 番号
                int instructionNumber = instruction.Number;

                // 这次保留下来的装配图番号（0 = 装配图行没有有效番号 / 还没保留）
                int keptNumber = 0;

                foreach (PartBasicInfo assembly in assemblyRows)
                {
                    if (removed.Contains(assembly) ||
                        !string.Equals(NormalizePartName(assembly.PartName), name, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (source == null)
                    {
                        source = assembly;
                        instruction.OverrideFrameKind(assembly.FrameKind);

                        // 装配图行下面就要删掉：它的「番号」交给要領図行接手，
                        // 画面上（以及「页码 + 番号 + 部品コード」的唯一键）仍然按装配图的编号走
                        instruction.OverrideNumber(assembly.Number);

                        if (assembly.Number > 0)
                        {
                            keptNumber = assembly.Number;
                        }

                        // 装配图行下面就要删掉：它从 01_アッセンブリ図_部品機能情報.csv 读到、
                        // 而 02_要領図_部品機能情報.csv 不读的「基本寸法」「切断寸法」补给要領図行，
                        // 否则一合并 切断寸法 就丢了（部品基本情報一覧 里看不到）
                        instruction.FillSizesIfEmpty(assembly.BasicSize, assembly.CutSize);

                        PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                            "  同部品名合并：部品名「{0}」→ 区分 取装配图 番号 {1} 的「{2}」，要領図 番号 {3} → {4}（図番 {5}）",
                            instruction.PartName, assembly.Number, assembly.FrameKind, instructionNumber,
                            keptNumber > 0
                                ? string.Format("装配图 番号 {0}（保留装配图的番号）", keptNumber)
                                : "原番号（装配图行没有有效番号）",
                            drawingNo));
                    }
                    else if (assembly.Number > 0 && assembly.Number != keptNumber)
                    {
                        // 一条明细只有一个「番号」：同名装配图行有多条时，只有第一条的番号能保留
                        PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                            "    番号 {0} 未保留（部品名「{1}」合并后只留要領図 1 条，已保留番号 {2}）",
                            assembly.Number, instruction.PartName, keptNumber));
                    }

                    removed.Add(assembly);
                    merged.Remove(assembly);
                    removedCount++;

                    PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                        "    删除装配图行：番号 {0} / 部品名「{1}」/ 区分「{2}」/ 部品コード「{3}」",
                        assembly.Number, assembly.PartName, assembly.FrameKind, assembly.PartCode));
                }
            }

            return removedCount;
        }

        /// <summary>位置前缀（第 2 / 3 步按位置拆条时加在部品名 / 部材名开头的字）。</summary>
        private static readonly char[] PositionPrefixChars = { '右', '左', '中', '上', '下' };

        /// <summary>
        /// 第 3 步合并之后的收尾：<b>「区分」还空着的行，用「同一个部品」的区分补上</b>
        /// （只补区分，不改部品名、也不删除任何行）。
        /// <para>
        /// 为什么需要：第 2 / 3 步按位置拆条时会<b>给部品名 / 部材名加位置前缀</b>（右 / 左、上 / 下），
        /// 而 <c>02_要領図_部品機能情報.csv</c> 没有「枠区分」列 —— 拆出来的行
        /// （例：本记录「右縦枠下部スペーサー」的原名是「縦枠下部スペーサー」）
        /// 在 <see cref="MergeInstructionWithAssembly"/> 里对不上装配图行时，区分 就一直空着。
        /// </para>
        /// <para>
        /// 查找顺序（只在本図番的行里找，先找到的优先）：
        /// <list type="number">
        ///   <item>部品名完全相同（<see cref="NormalizePartName"/> 规整后）；</item>
        ///   <item>去掉开头的位置前缀后部品名相同（<c>右縦枠下部スペーサー</c> → <c>縦枠下部スペーサー</c>）；</item>
        ///   <item>部材名完全相同（<c>右縦枠</c>）；</item>
        ///   <item>去掉开头的位置前缀后部材名相同（<c>右縦枠</c> → <c>縦枠</c>）。</item>
        /// </list>
        /// 同一个键上出现<b>两种以上</b>的区分时视为有歧义，跳过不补（记日志）。
        /// </para>
        /// </summary>
        /// <returns>补上「区分」的行数。</returns>
        private static int FillMissingFrameKind(List<PartBasicInfo> merged, string drawingNo,
            Action<LogKind, string> onLog)
        {
            if (merged == null || merged.Count == 0)
            {
                return 0;
            }

            Dictionary<string, PartBasicInfo> sources =
                new Dictionary<string, PartBasicInfo>(StringComparer.Ordinal);
            HashSet<string> ambiguous = new HashSet<string>(StringComparer.Ordinal);

            foreach (PartBasicInfo part in merged)
            {
                if (part == null || string.IsNullOrEmpty(part.FrameKind))
                {
                    continue;
                }

                foreach (string key in FrameKindLookupKeys(part))
                {
                    PartBasicInfo found;

                    if (!sources.TryGetValue(key, out found))
                    {
                        sources.Add(key, part);
                    }
                    else if (!string.Equals(found.FrameKind, part.FrameKind, StringComparison.Ordinal))
                    {
                        ambiguous.Add(key);
                    }
                }
            }

            if (sources.Count == 0)
            {
                return 0;
            }

            int filled = 0;

            foreach (PartBasicInfo part in merged)
            {
                if (part == null || !string.IsNullOrEmpty(part.FrameKind))
                {
                    continue;
                }

                PartBasicInfo source = FindFrameKindSource(sources, ambiguous, part);

                if (source == null)
                {
                    continue;
                }

                part.OverrideFrameKind(source.FrameKind);
                filled++;

                PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                    "  区分补全：番号 {0} 部品名「{1}」→ 区分「{2}」（取同部品 番号 {3} 的「{4}」，図番 {5}）",
                    part.Number, part.PartName, source.FrameKind, source.Number, source.PartName,
                    drawingNo));
            }

            return filled;
        }

        /// <summary>
        /// 按 <see cref="FillMissingFrameKind"/> 的查找顺序取「区分 的来源行」；
        /// 有歧义 / 一个都对不上时返回 <c>null</c>。
        /// </summary>
        private static PartBasicInfo FindFrameKindSource(IDictionary<string, PartBasicInfo> sources,
            ICollection<string> ambiguous, PartBasicInfo part)
        {
            foreach (string key in FrameKindLookupKeys(part))
            {
                // 同一个键上有两种以上的区分 → 判断不出该用哪个，跳过
                if (ambiguous != null && ambiguous.Contains(key))
                {
                    continue;
                }

                PartBasicInfo found;

                if (sources.TryGetValue(key, out found))
                {
                    return found;
                }
            }

            return null;
        }

        /// <summary>
        /// 「区分」查找用的键（按优先级）：部品名 → 去位置前缀的部品名 →
        /// 部材名 → 去位置前缀的部材名。空值 / 重复的键不产生。
        /// </summary>
        private static List<string> FrameKindLookupKeys(PartBasicInfo part)
        {
            List<string> keys = new List<string>(4);

            if (part == null)
            {
                return keys;
            }

            AddFrameKindKeys(keys, part.PartName, "部品:");
            AddFrameKindKeys(keys, part.MemberName, "部材:");

            return keys;
        }

        /// <summary>
        /// 把「原名 / 去掉开头位置前缀的名字」两个键加进列表。
        /// 例：<c>右縦枠下部スペーサー</c> → <c>部品:右縦枠下部スペーサー</c> /
        /// <c>部品:縦枠下部スペーサー</c>。
        /// </summary>
        private static void AddFrameKindKeys(IList<string> keys, string value, string prefix)
        {
            string name = NormalizePartName(value);

            if (name.Length == 0)
            {
                return;
            }

            AddFrameKindKey(keys, prefix + name);

            if (name.Length > 1 && Array.IndexOf(PositionPrefixChars, name[0]) >= 0)
            {
                AddFrameKindKey(keys, prefix + name.Substring(1));
            }
        }

        /// <summary>列表里还没有这条键时才加。</summary>
        private static void AddFrameKindKey(IList<string> keys, string key)
        {
            if (string.IsNullOrEmpty(key) || keys.Contains(key))
            {
                return;
            }

            keys.Add(key);
        }

        /// <summary>把 <see cref="FillMissingFrameKind"/> 补上的行数写进日志（0 行不写）。</summary>
        private static void ReportFilledFrameKind(int filled, Action<LogKind, string> onLog)
        {
            if (filled <= 0)
            {
                return;
            }

            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                "  区分 为空的 {0} 行已用同一个部品的区分补全", filled));
        }

        /// <summary>
        /// 部品名比较用的规整：NFKC（半角片假名 → 全角片假名、全角 ASCII → 半角）、
        /// 去掉全部空白（含全角空格）、英文转大写。
        /// 例：<c>部品セット（フラットレール）</c> 与 <c>部品セット(フラットレール)</c> 视为同名。
        /// <para>
        /// 库里的「部品名」登录时已转成半角片假名（见 <see cref="JapaneseTextConverter.ToHalfWidthKatakana"/>），
        /// PDF / Excel 原文多为全角，所以 NFKC 不能省：<c>上ﾚｰﾙ</c> 与 <c>上レール</c> 要当成同一个名字
        /// （第 3 步把要領図行与アッセンブリ図行合并时靠这里比对；部品基本信息画面的
        /// 「选中アッセンブリ図行 → 关联要領図行 标红」也用它，见 <see cref="IsSamePartNameForLink"/>）。
        /// </para>
        /// </summary>
        internal static string NormalizePartName(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            // NFKC：半角片假名 → 全角片假名（全角 ASCII → 半角也一并处理掉）
            string normalized = JapaneseTextConverter.NormalizeWidth(value);

            StringBuilder builder = new StringBuilder(normalized.Length);

            foreach (char c in normalized)
            {
                if (char.IsWhiteSpace(c))
                {
                    continue;
                }

                char ch = c;

                // 全角 ASCII（！～～）转半角，保证（ ）／　等写法差异不影响比较
                if (ch >= '\uFF01' && ch <= '\uFF5E')
                {
                    ch = (char)(ch - 0xFEE0);
                }

                builder.Append(char.ToUpperInvariant(ch));
            }

            return builder.ToString();
        }

        /// <summary>
        /// 两个「部品名」是否算<b>同一个部品</b>（部品基本信息画面：选中「アッセンブリ図」行时，
        /// 用这个判定哪些「要領図」行是它关联的明细，见 <c>PartBasicInfoForm.ApplyRelatedYoryoHighlight</c>）。
        /// <para>
        /// 判定与第 3 步的合并 / 补区分完全同一套：
        /// <see cref="NormalizePartName"/> 规整后相同；或去掉开头的右 / 左 / 中 / 上 / 下
        /// 位置前缀后相同（第 2 / 3 步按位置拆出来的「右縦枠」「左縦枠」也能对上装配图的「縦枠」）。
        /// 任一为空时返回 <c>false</c>（空部品名不参与关联）。
        /// </para>
        /// </summary>
        internal static bool IsSamePartNameForLink(string left, string right)
        {
            string a = NormalizePartName(left);
            string b = NormalizePartName(right);

            if (a.Length == 0 || b.Length == 0)
            {
                return false;
            }

            if (string.Equals(a, b, StringComparison.Ordinal))
            {
                return true;
            }

            return string.Equals(TrimPositionPrefix(a), TrimPositionPrefix(b), StringComparison.Ordinal);
        }

        /// <summary>去掉开头的单个位置前缀（<see cref="PositionPrefixChars"/>：右 / 左 / 中 / 上 / 下）。</summary>
        private static string TrimPositionPrefix(string normalizedName)
        {
            return normalizedName.Length > 1 && Array.IndexOf(PositionPrefixChars, normalizedName[0]) >= 0
                ? normalizedName.Substring(1)
                : normalizedName;
        }

        /// <summary>取该図番第 1 页已有的最大「番号」+1（没有行时返回 1）。</summary>
        private static int NextNumber(IList<PartBasicInfo> parts)
        {
            int max = 0;

            foreach (PartBasicInfo part in parts)
            {
                if (part != null && part.Page <= 1 && part.Number > max)
                {
                    max = part.Number;
                }
            }

            return max + 1;
        }

        /// <summary>
        /// 第 5 步「部品コード正規化」：读 <c>部品マスタ\Tbl_部品マスタ.csv</c>，
        /// 把部品基本信息表的「部品コード」按 <see cref="CmdPartCodeNormalizer"/> 的规则改写。
        ///
        /// <list type="bullet">
        ///   <item><b>规则 1</b>：部品コード 能在部品マスタ 第 1 列找到时，用该行的「色」（第 4 列）
        ///         把部品コード 里的颜色段换成一个 <c>□</c>（<c>MEACC429</c> → <c>MEA□429</c>）。
        ///         「色」只出现在「材質」（第 3 列）里时<b>不换</b> —— 例如 <c>LAVS639</c> 的 <c>S</c>
        ///         是材質 <c>LAVS</c> 的一部分，换掉就成了别的部品。</item>
        ///   <item><b>规则 2</b>：部品コード 里连续出现 2 个以上符号（<c>□□</c> / <c>〇〇</c> / <c>△△</c> …）时，
        ///         压成一个 <c>□</c>（<c>MEA□□405</c> → <c>MEA□405</c>）。单个符号（<c>MZA□968</c>）保持原样。</item>
        /// </list>
        ///
        /// <para>
        /// 这一步<b>不建行、不删行</b>，只改「部品コード」一列（<see cref="PartBasicInfoRepository.UpdatePartCodes"/>），
        /// 所以第 1 / 2 / 3 / 4 步写入的内容不会被冲掉。
        /// 已经是 <c>MEA□429</c> 的行不会再变，重复执行结果不变。
        /// 换完以后和同図番 / 同页码 / 同番号 的另一行撞键时，那一行跳过（记警告），其余行照常写入。
        /// </para>
        /// </summary>
        private static void NormalizePartCodes(IList<PdfClassification> targets, string outputDirectory,
            PartBasicInfoRepository repository, PartAnalysisSummary summary, Action<LogKind, string> onLog)
        {
            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Empty);
            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                "{0}按 {1}\\{2} 的「色」把部品コード 里的颜色换成 □，" +
                "再把连续的符号（□□ / 〇〇 / △△ …）压成一个 □（只改部品コード 一列）",
                CmdAnalysisSteps.PartCodeStep.LogHeader, CmdPartCodeNormalizer.FolderName,
                CmdPartCodeNormalizer.FileName));

            List<string> notes = new List<string>();
            string masterFile = CmdPartCodeNormalizer.ResolveDataSource(outputDirectory, notes);

            if (string.IsNullOrEmpty(masterFile))
            {
                foreach (string note in notes)
                {
                    PartAnalysisService.ReportLog(onLog, LogKind.Warning, "  " + note);
                }

                PartAnalysisService.ReportLog(onLog, LogKind.Warning,
                    "  找不到部品マスタ，跳过 " + CmdAnalysisSteps.PartCodeStep.Label);

                return;
            }

            PartAnalysisService.ReportLog(onLog, LogKind.Info, "  部品マスタ：" + masterFile);

            notes.Clear();
            CmdPartMasterIndex index = CmdPartCodeNormalizer.LoadIndex(masterFile, notes);

            foreach (string note in notes)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Warning, "  " + note);
            }

            if (index.EntryCount == 0)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Warning, string.Format(
                    "  部品マスタ 里没有读到有效明细（第 1 列 = 部品コード、第 3 列 = 材質、第 4 列 = 色），跳过 {0}",
                    CmdAnalysisSteps.PartCodeStep.Label));

                return;
            }

            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format("  读到部品コード {0} 件",
                index.EntryCount));

            if (index.DuplicateCount > 0)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Warning, string.Format(
                    "  部品マスタ 里有 {0} 条重复的部品コード（只用第一次出现的行）", index.DuplicateCount));
            }

            foreach (PdfClassification item in targets)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Stem))
                {
                    continue;
                }

                string drawingNo = item.Stem.Trim();

                try
                {
                    NormalizePartCodesForDrawing(drawingNo, repository, index, summary, onLog);
                }
                catch (Exception ex)
                {
                    summary.FailedFileCount++;

                    PartAnalysisService.ReportLog(onLog, LogKind.Error,
                        "  部品コード 正規化失败（図番 " + drawingNo + "）：" + ex.Message);
                }
            }

            if (summary.PartCodeRowCount == 0 && summary.PartCodeSkippedRowCount == 0)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Info,
                    "  部品コード 没有需要改写的地方（已经正規化过，或部品マスタ 里没有对应的色 / 连续符号）");
            }
        }

        /// <summary>
        /// 一个図番的第 5 步：读该図番的行 → 逐行正規化部品コード → 只更新「部品コード」列。
        /// 换完以后会和同図番 / 同页码 / 同番号 的另一行撞键的行先剔除（避免被唯一索引拒绝）。
        /// </summary>
        private static void NormalizePartCodesForDrawing(string drawingNo, PartBasicInfoRepository repository,
            CmdPartMasterIndex index, PartAnalysisSummary summary, Action<LogKind, string> onLog)
        {
            List<PartBasicInfo> parts = new List<PartBasicInfo>(repository.Query(drawingNo));

            if (parts.Count == 0)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Warning,
                    "  数据库里没有该図番的部品行，跳过部品コード 正規化（図番 " + drawingNo + "）");

                return;
            }

            // 换完不能和同図番里已有的「页码 / 番号 / 部品コード」相撞（撞了会被唯一索引拒绝）
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);

            foreach (PartBasicInfo part in parts)
            {
                if (part != null)
                {
                    keys.Add(BuildPartCodeKey(part.Page, part.Number, part.PartCode));
                }
            }

            List<PartCodeUpdate> updates = new List<PartCodeUpdate>();
            int colorCount = 0;
            int symbolCount = 0;
            int conflictCount = 0;

            foreach (PartBasicInfo part in parts)
            {
                if (part == null)
                {
                    continue;
                }

                PartCodeChangeKind kind;
                string normalized = CmdPartCodeNormalizer.Normalize(part.PartCode, index, out kind);

                if (kind == PartCodeChangeKind.None ||
                    string.Equals(normalized, part.PartCode, StringComparison.Ordinal))
                {
                    continue;
                }

                string oldKey = BuildPartCodeKey(part.Page, part.Number, part.PartCode);
                string newKey = BuildPartCodeKey(part.Page, part.Number, normalized);

                if (keys.Contains(newKey))
                {
                    conflictCount++;

                    PartAnalysisService.ReportLog(onLog, LogKind.Warning, string.Format(
                        "  页码 {0} / 番号 {1}：{2} → {3} 会和同一図番的另一行重复，跳过",
                        part.Page, part.Number, part.PartCode, normalized));

                    continue;
                }

                keys.Remove(oldKey);
                keys.Add(newKey);

                updates.Add(new PartCodeUpdate(part.Page, part.Number, part.PartCode, normalized));

                if (kind == PartCodeChangeKind.Color || kind == PartCodeChangeKind.ColorAndSymbol)
                {
                    colorCount++;
                }

                if (kind == PartCodeChangeKind.Symbol || kind == PartCodeChangeKind.ColorAndSymbol)
                {
                    symbolCount++;
                }
            }

            if (updates.Count == 0)
            {
                summary.PartCodeSkippedRowCount += conflictCount;

                return;
            }

            int failedRowCount;
            int written = repository.UpdatePartCodes(drawingNo, updates, out failedRowCount);

            summary.PartCodeRowCount += written;
            summary.PartCodeColorRowCount += colorCount;
            summary.PartCodeSymbolRowCount += symbolCount;
            summary.PartCodeSkippedRowCount += conflictCount + failedRowCount;
            summary.PartCodeDrawingCount++;

            PartAnalysisService.ReportLog(onLog, LogKind.Info, string.Format(
                "  部品コード 正規化：{0} 行（色 {1} / 连续符号 {2}）← 図番 {3}",
                written, colorCount, symbolCount, drawingNo));

            if (failedRowCount > 0)
            {
                PartAnalysisService.ReportLog(onLog, LogKind.Warning, string.Format(
                    "  有 {0} 行因为和别的行重复没能写入（部品コード 保持原样），请手工确认", failedRowCount));
            }
        }

        /// <summary>第 5 步的定位键：页码 / 番号 / 部品コード（与表的唯一索引一致）。</summary>
        private static string BuildPartCodeKey(int page, int number, string partCode)
        {
            return string.Format("{0}\u0001{1}\u0001{2}", page, number, partCode ?? string.Empty);
        }

        /// <summary>
        /// 第 6 步的分组：同一図番内「<b>部品名</b> / 区分 / 参照元 / 部品コード / H・W 上下限」
        /// 全部相同的 2 行以上。
        /// </summary>
        private sealed class UsageKindGroup
        {
            public UsageKindGroup(string partName, string partCode)
            {
                PartName = partName ?? string.Empty;
                PartCode = partCode ?? string.Empty;
                Parts = new List<PartBasicInfo>();
            }

            /// <summary>部品名（组内相同；右縦枠… / 左縦枠… 这种按位置拆开的行属于不同的组）。</summary>
            public string PartName { get; private set; }

            /// <summary>部品コード（组内相同，用来查拾い出し表）。</summary>
            public string PartCode { get; private set; }

            /// <summary>组内的行（顺序 = <see cref="PartBasicInfoRepository.Query"/> 的顺序 = 页码 → 番号）。</summary>
            public List<PartBasicInfo> Parts { get; private set; }
        }

        /// <summary>生成一行中文汇总（界面状态栏与对话框共用）。</summary>
        public static string BuildSummaryText(PartAnalysisSummary summary)
        {
            if (summary == null)
            {
                return string.Empty;
            }

            return string.Format(
                "対象 {0} 个：登录成功 {1}，无部品数据 {2}，缺少数据文件 {3}，失败 {4}；共登录 {5} 行（坐标一致 {6} / 不符 {7}）；" +
                "要領図部品 {8} 行（02 文件 {9} 个 / 缺 {10}）；" +
                "特注品.json 部品 {11} 行（明细 {12} 条 / {13} 个図番）；" +
                "按圈号分割 {14} 行（{15} 个部品 / {16} 个図番）；" +
                "部品コード 正規化 {17} 行（色 {18} / 连续符号 {19} / 跳过 {20}）；" +
                "使い分け {21} 行（{22} 组 / {23} 个図番 / 未命中 {24} 组）",
                summary.TargetCount, summary.SavedFileCount, summary.NoDataFileCount,
                summary.MissingTableFileCount, summary.FailedFileCount,
                summary.SavedRowCount, summary.VerifiedPassedCount, summary.VerifiedFailedCount,
                summary.InstructionRowCount, summary.InstructionFileCount, summary.InstructionMissingFileCount,
                summary.TzRowCount, summary.TzEntryCount, summary.TzDrawingCount,
                summary.SplitRowCount, summary.SplitGroupCount, summary.SplitDrawingCount,
                summary.PartCodeRowCount, summary.PartCodeColorRowCount, summary.PartCodeSymbolRowCount,
                summary.PartCodeSkippedRowCount,
                summary.UsageKindRowCount, summary.UsageKindGroupCount, summary.UsageKindDrawingCount,
                summary.UsageKindMissGroupCount);
        }
    }
}
