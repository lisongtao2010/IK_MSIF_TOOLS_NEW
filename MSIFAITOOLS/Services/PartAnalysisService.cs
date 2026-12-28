using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace MSIFAITOOLS.Services
{
    /// <summary>单个 PDF 的 AI 分析 + 登录结果状态。</summary>
    internal enum PartAnalysisFileStatus
    {
        /// <summary>没有 plu_table.txt（尚未执行分解）。</summary>
        MissingTableFile,

        /// <summary>【CMD 分析】没有部品表文件（アッセンブリ図 的 01 CSV / 基本図 的 tables / 要領図 的 02 CSV）。</summary>
        MissingLtStep1File,

        /// <summary>AI 没有提取到部品明细（无符合表头或番号不连续等）。</summary>
        NoPartData,

        /// <summary>已提取并登录到数据库。</summary>
        Saved,

        /// <summary>分析或登录失败。</summary>
        Failed
    }

    /// <summary>单个 PDF 的分析结果。</summary>
    internal sealed class PartAnalysisFileResult
    {
        public PartAnalysisFileResult(string filePath, string drawingNo, PartAnalysisFileStatus status,
            int partCount, int savedCount, string message)
        {
            FilePath = filePath ?? string.Empty;
            DrawingNo = drawingNo ?? string.Empty;
            Status = status;
            PartCount = partCount;
            SavedCount = savedCount;
            Message = message ?? string.Empty;
        }

        /// <summary>PDF 完整路径。</summary>
        public string FilePath { get; private set; }

        /// <summary>図番。</summary>
        public string DrawingNo { get; private set; }

        /// <summary>处理状态。</summary>
        public PartAnalysisFileStatus Status { get; private set; }

        /// <summary>AI 提取到的条数。</summary>
        public int PartCount { get; private set; }

        /// <summary>写入数据库的条数。</summary>
        public int SavedCount { get; private set; }

        /// <summary>补充说明（错误信息 / 提示）。</summary>
        public string Message { get; private set; }
    }

    /// <summary>一次 AI 分析的汇总结果。</summary>
    internal sealed class PartAnalysisSummary
    {
        public PartAnalysisSummary(string databasePath)
        {
            DatabasePath = databasePath ?? string.Empty;
            Files = new List<PartAnalysisFileResult>();
        }

        /// <summary>数据库文件路径。</summary>
        public string DatabasePath { get; private set; }

        /// <summary>各 PDF 的处理结果。</summary>
        public IList<PartAnalysisFileResult> Files { get; private set; }

        /// <summary>一览中被判定为 アッセンブリ図 / 基本図 / 要領図 的 PDF 数量。</summary>
        public int TargetCount { get; set; }

        /// <summary>成功登录的 PDF 数量。</summary>
        public int SavedFileCount { get; set; }

        /// <summary>没有提取到部品数据的 PDF 数量。</summary>
        public int NoDataFileCount { get; set; }

        /// <summary>缺少部品表文件（01 CSV / tables / 02 CSV）的 PDF 数量。</summary>
        public int MissingTableFileCount { get; set; }

        /// <summary>失败的 PDF 数量。</summary>
        public int FailedFileCount { get; set; }

        /// <summary>写入数据库的总行数。</summary>
        public int SavedRowCount { get; set; }

        /// <summary>坐标校验一致 / 不符的条数。</summary>
        public int VerifiedPassedCount { get; set; }

        /// <summary>坐标校验不符的条数。</summary>
        public int VerifiedFailedCount { get; set; }

        /// <summary>追加步骤（要領図 部品）：处理到的 アッセンブリ図 数量。</summary>
        public int InstructionDrawingCount { get; set; }

        /// <summary>追加步骤（要領図 部品）：读到的 02_要領図_部品機能情報.csv 个数。</summary>
        public int InstructionFileCount { get; set; }

        /// <summary>追加步骤（要領図 部品）：品種命中（清单「品種」列）并登录的行数。</summary>
        public int InstructionRowCount { get; set; }

        /// <summary>追加步骤（要領図 部品）：缺少 01 / 02 文件的个数。</summary>
        public int InstructionMissingFileCount { get; set; }

        /// <summary>追加步骤（按圈号分割）：实际分割了部品行的 アッセンブリ図 数量。</summary>
        public int SplitDrawingCount { get; set; }

        /// <summary>追加步骤（按圈号分割）：被分割的部品行数。</summary>
        public int SplitGroupCount { get; set; }

        /// <summary>追加步骤（按圈号分割）：因分割新增的行数。</summary>
        public int SplitRowCount { get; set; }

        /// <summary>追加步骤（特注品.json 部品）：处理到的 アッセンブリ図 数量。</summary>
        public int TzDrawingCount { get; set; }

        /// <summary>追加步骤（特注品.json 部品）：读到的 特注品.json 明细条数。</summary>
        public int TzEntryCount { get; set; }

        /// <summary>追加步骤（特注品.json 部品）：品種命中装配图品種（清单「品種」列）并登录的行数。</summary>
        public int TzRowCount { get; set; }

        /// <summary>追加步骤（使い分け自動設定）：找到的多行组数量（7 个字段全同、且拾い出し表里命中部品コード）。</summary>
        public int UsageKindGroupCount { get; set; }

        /// <summary>追加步骤（使い分け自動設定）：写入了「使い分け」的行数。</summary>
        public int UsageKindRowCount { get; set; }

        /// <summary>追加步骤（使い分け自動設定）：处理到的 アッセンブリ図 数量。</summary>
        public int UsageKindDrawingCount { get; set; }

        /// <summary>追加步骤（使い分け自動設定）：7 个字段全同但拾い出し表里找不到部品コード的组数。</summary>
        public int UsageKindMissGroupCount { get; set; }

        /// <summary>追加步骤（部品コード正規化）：部品コード 被改写的行数。</summary>
        public int PartCodeRowCount { get; set; }

        /// <summary>追加步骤（部品コード正規化）：其中「色 → □」改写的行数。</summary>
        public int PartCodeColorRowCount { get; set; }

        /// <summary>追加步骤（部品コード正規化）：其中「连续符号 → 一个 □」改写的行数。</summary>
        public int PartCodeSymbolRowCount { get; set; }

        /// <summary>追加步骤（部品コード正規化）：处理到的 アッセンブリ図 数量。</summary>
        public int PartCodeDrawingCount { get; set; }

        /// <summary>追加步骤（部品コード正規化）：因唯一索引冲突没写成功的行数。</summary>
        public int PartCodeSkippedRowCount { get; set; }
    }

    /// <summary>
    /// AI 分析编排服务（历史实现：只处理アッセンブリ図）：遍历一览中分类为「アッセンブリ図」的 PDF，
    /// 用 AI 解析其 plu_table.txt 取得【部品基本信息列表】，
    /// 用 xy.txt 的文字坐标校验，最后登录到 SQLite 的部品基本信息表。
    /// <para>
    /// 当前主界面【AI 分析】按钮已改为「特注品记录的数量设定」，本类的 AnalyzeAndSave 仅供兼容 / 回退；
    /// 【CMD 分析】只复用 <see cref="SelectAssemblyTargets"/> / <see cref="SelectBasicTargets"/> /
    /// <see cref="SelectInstructionTargets"/> 这些静态工具。
    /// </para>
    /// </summary>
    internal sealed class PartAnalysisService
    {
        /// <summary>
        /// 【开发调试开关】true 时只分析 <see cref="DebugSingleFileName"/> 指定的 PDF，
        /// 便于开发阶段反复验证同一份图纸（其余「アッセンブリ図」全部跳过）。
        /// 发布前请改回 false（false 时分析所有「アッセンブリ図」）。
        /// </summary>
        public const bool DebugSingleFileOnly = false;

        /// <summary>【开发调试】只分析的文件名（仅在 DebugSingleFileOnly = true 时生效，忽略大小写）。</summary>
        public const string DebugSingleFileName = "H310U10004.pdf";

        private readonly AiApiOptions _options;

        private readonly string _databasePath;

        public PartAnalysisService(AiApiOptions options, string databasePath)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            _options = options;
            _databasePath = string.IsNullOrWhiteSpace(databasePath)
                ? PartBasicInfoRepository.ResolveDatabasePath()
                : databasePath;
        }

        /// <summary>本次使用的数据库路径。</summary>
        public string DatabasePath
        {
            get { return _databasePath; }
        }

        /// <summary>
        /// 分析一览中「アッセンブリ図」的 PDF 并登录到 SQLite，返回汇总结果。
        /// 每个 PDF 的分解结果位于 &lt;输出根目录&gt;\&lt;図番号&gt;\（plu_table.txt / xy.txt）。
        /// <para>
        /// <b>已停用</b>：主界面【AI 分析】按钮不再调用本方法（现为特注品记录的「数量」设定），
        /// 代码保留仅为兼容/回退；<see cref="SelectAssemblyTargets"/> 等静态工具仍被【CMD 分析】使用。
        /// </para>
        /// </summary>
        /// <param name="classifications">一览（分类结果）数据。</param>
        /// <param name="outputDirectory">分解输出根目录（&lt;PDF 文件夹&gt;\AiAppData）。</param>
        /// <param name="onLog">日志回调（kind, message）。</param>
        public PartAnalysisSummary AnalyzeAndSave(IList<PdfClassification> classifications,
            string outputDirectory, Action<LogKind, string> onLog)
        {
            if (!_options.IsConfigured)
            {
                throw new InvalidOperationException(
                    "未配置 AI 调用方式：请在程序内【AI 设置】中填写 API Key，" +
                    "或把「调用方式」切换为「本地 Claude Code CLI」" +
                    "（也可使用 App.config 的 AiApiKey 或环境变量 MSIF_AI_API_KEY）。");
            }

            if (string.IsNullOrWhiteSpace(outputDirectory) || !Directory.Exists(outputDirectory))
            {
                throw new DirectoryNotFoundException(
                    "找不到分解输出目录（请先执行【开始分解】）：" + outputDirectory);
            }

            PartAnalysisSummary summary = new PartAnalysisSummary(_databasePath);

            ReportLog(onLog, LogKind.Info, "AI 配置：" + _options.Describe());
            ReportLog(onLog, LogKind.Info, "部品基本信息数据库：" + _databasePath);

            AiPromptSet prompts = AiPromptStore.Load();
            ReportLog(onLog, LogKind.Info, "AI 提示语：" + prompts.Source);

            if (!string.IsNullOrEmpty(AiPromptStore.LastLoadError))
            {
                ReportLog(onLog, LogKind.Warning, "  " + AiPromptStore.LastLoadError);
            }

            List<PdfClassification> assemblyTargets = SelectAssemblyTargets(classifications);

            if (assemblyTargets.Count == 0)
            {
                ReportLog(onLog, LogKind.Warning,
                    "一览中没有分类为「" + PdfCategoryNames.Assembly + "」的 PDF，无需分析。");

                return summary;
            }

            ReportLog(onLog, LogKind.Info, string.Format("待分析「{0}」PDF：{1} 个",
                PdfCategoryNames.Assembly, assemblyTargets.Count));

            // 【开发调试】DebugSingleFileOnly = true 时只保留指定文件
            List<PdfClassification> targets = ApplyDebugFilter(assemblyTargets);
            summary.TargetCount = targets.Count;

            if (DebugSingleFileOnly && targets.Count != assemblyTargets.Count)
            {
                ReportLog(onLog, LogKind.Warning, string.Format(
                    "【调试模式】只分析指定文件：{0}（其余 {1} 个跳过；发布前请把 PartAnalysisService.DebugSingleFileOnly 改为 false）",
                    DebugSingleFileName, assemblyTargets.Count - targets.Count));
            }

            if (targets.Count == 0)
            {
                ReportLog(onLog, LogKind.Warning,
                    "【调试模式】一览中没有「" + DebugSingleFileName + "」，本次不分析。");

                return summary;
            }

            using (PartBasicInfoRepository repository = new PartBasicInfoRepository(_databasePath))
            {
                AiPartAnalyzer analyzer = new AiPartAnalyzer(new ChatCompletionClient(_options));

                for (int index = 0; index < targets.Count; index++)
                {
                    AnalyzeOne(targets[index], index + 1, targets.Count, outputDirectory,
                        analyzer, repository, summary, onLog);
                }
            }

            return summary;
        }

        /// <summary>处理单个 PDF（异常在此捕获，保证批量分析不中断）。</summary>
        private void AnalyzeOne(PdfClassification item, int index, int total, string outputDirectory,
            AiPartAnalyzer analyzer, PartBasicInfoRepository repository,
            PartAnalysisSummary summary, Action<LogKind, string> onLog)
        {
            string stem = Path.GetFileNameWithoutExtension(item.FilePath);

            ReportLog(onLog, LogKind.Info, string.Format("[{0}/{1}] AI 分析：{2}", index, total, item.FileName));

            // 该 PDF 的分解结果都在 <输出根目录>\<図番号>\ 下（文件名不含 PDF 名）
            string pdfOutputDirectory = string.IsNullOrWhiteSpace(outputDirectory)
                ? null
                : PdfSplitService.GetPdfOutputDirectory(outputDirectory, stem);

            string tablePath = pdfOutputDirectory == null
                ? null
                : Path.Combine(pdfOutputDirectory, PdfSplitService.PluTableFileName);

            if (string.IsNullOrEmpty(tablePath) || !File.Exists(tablePath))
            {
                summary.MissingTableFileCount++;
                summary.Files.Add(new PartAnalysisFileResult(item.FilePath, stem,
                    PartAnalysisFileStatus.MissingTableFile, 0, 0, "缺少表格文件：" + tablePath));
                ReportLog(onLog, LogKind.Warning,
                    "  跳过：找不到 " + PdfSplitService.PluTableFileName + "（请先执行【开始分解】）");

                return;
            }

            string xyPath = Path.Combine(pdfOutputDirectory, PdfSplitService.XyFileName);

            try
            {
                AiPartAnalysisResult result = analyzer.Analyze(item.FilePath, tablePath, xyPath);

                foreach (string note in result.Notes)
                {
                    ReportLog(onLog, LogKind.Info, "  提示：" + note);
                }

                if (result.Parts.Count == 0)
                {
                    summary.NoDataFileCount++;
                    summary.Files.Add(new PartAnalysisFileResult(item.FilePath, result.DrawingNo,
                        PartAnalysisFileStatus.NoPartData, 0, 0, "未提取到部品明细"));
                    ReportLog(onLog, LogKind.Warning, "  未提取到部品明细（表格标题可能不含「番号 / 部品名」）");

                    return;
                }

                int saved = repository.Save(result.DrawingNo, result.Parts);

                summary.SavedFileCount++;
                summary.SavedRowCount += saved;
                summary.VerifiedPassedCount += CountStatus(result.Parts, PartVerifyStatus.Passed);
                summary.VerifiedFailedCount += CountStatus(result.Parts, PartVerifyStatus.Failed);
                summary.Files.Add(new PartAnalysisFileResult(item.FilePath, result.DrawingNo,
                    PartAnalysisFileStatus.Saved, result.Parts.Count, saved, string.Empty));

                ReportLog(onLog, LogKind.Success,
                    string.Format("  登录成功：{0} 条（図番 {1}）", saved, result.DrawingNo));

                LogSampleRows(onLog, result.Parts);
            }
            catch (Exception ex)
            {
                summary.FailedFileCount++;
                summary.Files.Add(new PartAnalysisFileResult(item.FilePath, stem,
                    PartAnalysisFileStatus.Failed, 0, 0, ex.Message));
                ReportLog(onLog, LogKind.Error, "  分析失败：" + ex.Message);
            }
        }

        /// <summary>从一览中挑出「アッセンブリ図」（分类来自 PdfInfoList.txt，本画面不改判）。</summary>
        public static List<PdfClassification> SelectAssemblyTargets(IList<PdfClassification> classifications)
        {
            List<PdfClassification> targets = new List<PdfClassification>();

            if (classifications == null)
            {
                return targets;
            }

            foreach (PdfClassification item in classifications)
            {
                if (item == null || string.IsNullOrEmpty(item.FilePath))
                {
                    continue;
                }

                if (item.Category == PdfCategory.Assembly)
                {
                    targets.Add(item);
                }
            }

            return targets;
        }

        /// <summary>
        /// 从一览中挑出<b>「基本図」</b>（分类来自 PdfInfoList.txt，本画面不改判）。
        /// <para>
        /// 【CMD 分析】第 1 步除了アッセンブリ図 也处理基本図：基本図 的部品表「備考」列写着
        /// <b>参照先</b>（如 <c>H310C10004/C10011/C10018</c>），入库时按斜线拆条、每条「参照元」= 一个参照先
        /// （见 <see cref="CmdPartAnalyzer.SplitReferenceTagRows"/>）。
        /// </para>
        /// </summary>
        public static List<PdfClassification> SelectBasicTargets(IList<PdfClassification> classifications)
        {
            List<PdfClassification> targets = new List<PdfClassification>();

            if (classifications == null)
            {
                return targets;
            }

            foreach (PdfClassification item in classifications)
            {
                if (item == null || string.IsNullOrEmpty(item.FilePath))
                {
                    continue;
                }

                if (item.Category == PdfCategory.Basic)
                {
                    targets.Add(item);
                }
            }

            return targets;
        }

        /// <summary>
        /// 从一览中挑出<b>「加工図」</b>（分类来自 PdfInfoList.txt，本画面不改判）。
        /// <para>
        /// 【CMD 分析】第 1 步除了アッセンブリ図 / 基本図 / 要領図 也处理加工図：加工図 的部品表
        /// 要把「見込み表」（表头含「見込み」）与「不带标题的部品表」（部品名 末尾 = 見込み + 部品コード）
        /// 反序配对（见 <see cref="CmdMachiningPartAnalyzer"/>），入库后数据来源 = <see cref="PartSourceKind.CmdMachining"/>。
        /// </para>
        /// </summary>
        public static List<PdfClassification> SelectMachiningTargets(IList<PdfClassification> classifications)
        {
            List<PdfClassification> targets = new List<PdfClassification>();

            if (classifications == null)
            {
                return targets;
            }

            foreach (PdfClassification item in classifications)
            {
                if (item == null || string.IsNullOrEmpty(item.FilePath))
                {
                    continue;
                }

                if (item.Category == PdfCategory.Machining)
                {
                    targets.Add(item);
                }
            }

            return targets;
        }

        /// <summary>
        /// 从一览中挑出<b>「要領図」</b>（分类来自 PdfInfoList.txt，本画面不改判）。
        /// <para>
        /// 【CMD 分析】第 1 步除了アッセンブリ図 / 基本図 也处理要領図：要領図 自身的部品表
        /// <c>02_要領図_部品機能情報.csv</c> 直接登录到该要領図 的図番下，
        /// 这样【部品信息】打开要領図 的 PDF 时也能看到它自己的部品明细
        /// （第 3 步「要領図部品追加」仍负责把同一份明细挂到装配图名下）。
        /// </para>
        /// </summary>
        public static List<PdfClassification> SelectInstructionTargets(IList<PdfClassification> classifications)
        {
            List<PdfClassification> targets = new List<PdfClassification>();

            if (classifications == null)
            {
                return targets;
            }

            foreach (PdfClassification item in classifications)
            {
                if (item == null || string.IsNullOrEmpty(item.FilePath))
                {
                    continue;
                }

                if (item.Category == PdfCategory.Instruction)
                {
                    targets.Add(item);
                }
            }

            return targets;
        }

        /// <summary>当前是否处于「只分析指定文件」的调试模式。</summary>
        public static bool IsDebugSingleFileMode
        {
            get { return DebugSingleFileOnly; }
        }

        /// <summary>
        /// 调试模式（<see cref="DebugSingleFileOnly"/> = true）下只保留文件名等于
        /// <see cref="DebugSingleFileName"/> 的 PDF（忽略大小写）；开关为 false 时原样返回。
        /// 界面侧在调用 <see cref="AnalyzeAndSave"/> 之前也可先调用本方法，
        /// 让进度、日志中的「N 个 PDF」与实际分析数量一致。
        /// </summary>
        public static List<PdfClassification> ApplyDebugFilter(IList<PdfClassification> targets)
        {
            List<PdfClassification> filtered = new List<PdfClassification>();

            if (targets == null || targets.Count == 0)
            {
                return filtered;
            }

            foreach (PdfClassification item in targets)
            {
                if (item == null)
                {
                    continue;
                }

                if (!DebugSingleFileOnly ||
                    string.Equals(item.FileName, DebugSingleFileName, StringComparison.OrdinalIgnoreCase))
                {
                    filtered.Add(item);
                }
            }

            return filtered;
        }

        /// <summary>统计指定校验状态的条数。</summary>
        public static int CountStatus(IList<PartBasicInfo> parts, string status)
        {
            int count = 0;

            foreach (PartBasicInfo part in parts)
            {
                if (string.Equals(part.VerifyStatus, status, StringComparison.Ordinal))
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>把前几条明细打印到日志，便于确认提取结果。</summary>
        public static void LogSampleRows(Action<LogKind, string> onLog, IList<PartBasicInfo> parts)
        {
            const int MaxSampleCount = 3;

            for (int index = 0; index < parts.Count && index < MaxSampleCount; index++)
            {
                PartBasicInfo part = parts[index];

                ReportLog(onLog, LogKind.Info, string.Format("    {0}：{1} / {2} / 員数 {3} / {4}",
                    part.ToShortText(), part.FrameKind, part.PartDrawingNo, part.Quantity, part.VerifyStatus));
            }

            if (parts.Count > MaxSampleCount)
            {
                ReportLog(onLog, LogKind.Info,
                    string.Format("    ...（共 {0} 条）", parts.Count.ToString(CultureInfo.InvariantCulture)));
            }
        }

        public static void ReportLog(Action<LogKind, string> onLog, LogKind kind, string message)
        {
            if (onLog != null)
            {
                onLog(kind, message);
            }
        }

        /// <summary>生成一行中文汇总（界面状态栏与对话框共用）。</summary>
        public static string BuildSummaryText(PartAnalysisSummary summary)
        {
            if (summary == null)
            {
                return string.Empty;
            }

            return string.Format(
                "対象 {0} 个：登录成功 {1}，无部品数据 {2}，缺少表格 {3}，失败 {4}；共登录 {5} 行（坐标一致 {6} / 不符 {7}）",
                summary.TargetCount, summary.SavedFileCount, summary.NoDataFileCount,
                summary.MissingTableFileCount, summary.FailedFileCount, summary.SavedRowCount,
                summary.VerifiedPassedCount, summary.VerifiedFailedCount);
        }
    }
}
