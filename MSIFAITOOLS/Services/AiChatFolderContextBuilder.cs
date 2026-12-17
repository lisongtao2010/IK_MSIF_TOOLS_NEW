using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace MSIFAITOOLS.Services
{
    /// <summary>
    /// 悬浮 AI 机器人 → 右键「AI 对话面板」时，给 AI 的「当前文件夹」快照：
    /// 文件夹路径、文件清单（文件名 / 大小 / 修改时间）、以及文本 / PDF / Excel 文件的开头摘录。
    /// </summary>
    internal sealed class AiChatFolderContext
    {
        public AiChatFolderContext(string folderPath, IList<string> filePaths, string contentText)
        {
            FolderPath = folderPath ?? string.Empty;
            FilePaths = filePaths ?? new List<string>();
            ContentText = contentText ?? string.Empty;
        }

        /// <summary>当前选择的文件夹路径。</summary>
        public string FolderPath { get; private set; }

        /// <summary>文件夹第一层的所有文件（完整路径，按文件名排序；不递归子文件夹）。</summary>
        public IList<string> FilePaths { get; private set; }

        /// <summary>拼好的文件夹信息和内容摘录文本（直接交给 AI 的系统提示词）。</summary>
        public string ContentText { get; private set; }
    }

    /// <summary>
    /// 生成 <see cref="AiChatFolderContext"/>：只读取第一层文件，限制文件数量与摘录总长度，
    /// 避免文件夹很大时把提示词撑爆。不修改、不创建任何文件（只读访问）。
    /// </summary>
    internal static class AiChatFolderContextBuilder
    {
        /// <summary>文件清单最多列出的文件数。</summary>
        public const int MaxListedFiles = 300;

        /// <summary>子文件夹（第一层）最多列出的数量。</summary>
        public const int MaxListedDirectories = 50;

        /// <summary>所有文件内容摘录合计的最大字符数。</summary>
        public const int MaxContentChars = 30000;

        /// <summary>单个文件最多摘录的字符数。</summary>
        public const int MaxCharsPerFile = 6000;

        /// <summary>每个 PDF 最多摘录的页数（从第 1 页开始）。</summary>
        public const int MaxPdfPages = 3;

        /// <summary>每个 Excel 最多摘录的行数（第一个工作表，从第 1 行开始）。</summary>
        public const int MaxExcelRows = 40;

        /// <summary>每个 Excel 行最多摘录的列数。</summary>
        public const int MaxExcelColumns = 30;

        /// <summary>按纯文本摘录的文件扩展名（小写，含点）。</summary>
        private static readonly string[] TextExtensions = new string[]
        {
            ".txt", ".csv", ".tsv", ".md", ".json", ".xml", ".ini", ".cfg", ".conf",
            ".log", ".yaml", ".yml", ".html", ".htm", ".sql", ".cs", ".py", ".ps1", ".bat", ".cmd"
        };

        /// <summary>
        /// 列举文件夹第一层的文件（完整路径，按文件名排序）。文件夹不存在或读取失败时返回空列表。
        /// </summary>
        public static List<string> ListFiles(string folderPath)
        {
            List<string> files = new List<string>();

            if (string.IsNullOrWhiteSpace(folderPath))
            {
                return files;
            }

            try
            {
                if (!Directory.Exists(folderPath))
                {
                    return files;
                }

                files.AddRange(Directory.GetFiles(folderPath, "*", SearchOption.TopDirectoryOnly));
            }
            catch (Exception)
            {
                return files;
            }

            files.Sort(delegate(string left, string right)
            {
                return StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(left), Path.GetFileName(right));
            });

            return files;
        }

        /// <summary>列举文件夹第一层的子文件夹（完整路径，按名称排序）。</summary>
        public static List<string> ListDirectories(string folderPath)
        {
            List<string> directories = new List<string>();

            if (string.IsNullOrWhiteSpace(folderPath))
            {
                return directories;
            }

            try
            {
                if (!Directory.Exists(folderPath))
                {
                    return directories;
                }

                directories.AddRange(Directory.GetDirectories(folderPath, "*", SearchOption.TopDirectoryOnly));
            }
            catch (Exception)
            {
                return directories;
            }

            directories.Sort(delegate(string left, string right)
            {
                return StringComparer.OrdinalIgnoreCase.Compare(Path.GetFileName(left), Path.GetFileName(right));
            });

            return directories;
        }

        /// <summary>
        /// 根据文件夹路径生成上下文快照。文件夹不存在也会返回一个可读的说明文本（不抛异常）。
        /// </summary>
        public static AiChatFolderContext Build(string folderPath)
        {
            string folder = (folderPath ?? string.Empty).Trim();
            List<string> files = ListFiles(folder);

            if (folder.Length == 0 || !Directory.Exists(folder))
            {
                StringBuilder missing = new StringBuilder();
                missing.AppendLine("【当前文件夹】");
                missing.AppendLine(folder.Length == 0 ? "（未选择文件夹）" : folder);
                missing.AppendLine("该文件夹不存在或无法读取。");

                return new AiChatFolderContext(folder, files, missing.ToString().TrimEnd());
            }

            StringBuilder builder = new StringBuilder();
            builder.AppendLine("【当前文件夹】");
            builder.AppendLine(folder);
            builder.AppendLine("文件数量：" + files.Count.ToString(CultureInfo.InvariantCulture) + "（不包含子文件夹）");

            List<string> directories = ListDirectories(folder);

            if (directories.Count > 0)
            {
                builder.AppendLine();
                builder.AppendLine("【子文件夹（第一层）】");
                int listedDirectories = Math.Min(directories.Count, MaxListedDirectories);

                for (int i = 0; i < listedDirectories; i++)
                {
                    builder.AppendLine("- " + Path.GetFileName(directories[i]));
                }

                if (directories.Count > listedDirectories)
                {
                    builder.AppendLine("…（其余 " +
                        (directories.Count - listedDirectories).ToString(CultureInfo.InvariantCulture) +
                        " 个子文件夹未列出）");
                }
            }

            builder.AppendLine();
            builder.AppendLine("【文件清单】");

            if (files.Count == 0)
            {
                builder.AppendLine("（文件夹中没有文件）");
            }
            else
            {
                int listedFiles = Math.Min(files.Count, MaxListedFiles);

                for (int i = 0; i < listedFiles; i++)
                {
                    string file = files[i];
                    builder.Append("- ").Append(Path.GetFileName(file));

                    string metadata = BuildFileMetadata(file);

                    if (metadata.Length > 0)
                    {
                        builder.Append("（").Append(metadata).Append("）");
                    }

                    builder.AppendLine();
                }

                if (files.Count > listedFiles)
                {
                    builder.AppendLine("…（只列出前 " + listedFiles.ToString(CultureInfo.InvariantCulture) +
                        " 个文件，其余 " + (files.Count - listedFiles).ToString(CultureInfo.InvariantCulture) + " 个未列出）");
                }
            }

            builder.AppendLine();
            builder.AppendLine("【文件内容摘录】");
            builder.AppendLine("（只摘录文本 / PDF / Excel 文件的开头部分；超过上限的内容会被省略。）");

            int remaining = MaxContentChars;
            int extractedCount = 0;

            for (int i = 0; i < files.Count && remaining > 0; i++)
            {
                string file = files[i];

                if (!IsContentSupported(file))
                {
                    continue;
                }

                string excerpt;

                try
                {
                    excerpt = BuildFileExcerpt(file, Math.Min(MaxCharsPerFile, remaining));
                }
                catch (Exception ex)
                {
                    excerpt = "（无法读取该文件：" + Shorten(ex.Message, 120) + "）";
                }

                if (string.IsNullOrEmpty(excerpt))
                {
                    continue;
                }

                if (excerpt.Length > remaining)
                {
                    excerpt = Truncate(excerpt, remaining, "\n（已达到摘录上限，已截断）");
                }

                builder.AppendLine();
                builder.AppendLine("----- 文件：" + Path.GetFileName(file) + " -----");
                builder.AppendLine(excerpt);

                remaining -= excerpt.Length;
                extractedCount++;
            }

            if (extractedCount == 0)
            {
                builder.AppendLine("（没有可摘录的文本 / PDF / Excel 内容）");
            }
            else if (remaining <= 0)
            {
                builder.AppendLine("（已达到文件内容摘录总上限，其余文件只列出文件名）");
            }

            return new AiChatFolderContext(folder, files, builder.ToString().TrimEnd());
        }

        /// <summary>该文件是否支持内容摘录（文本 / PDF / Excel）。</summary>
        public static bool IsContentSupported(string filePath)
        {
            string extension = Path.GetExtension(filePath);

            if (string.IsNullOrEmpty(extension))
            {
                return false;
            }

            extension = extension.ToLowerInvariant();

            if (extension == ".pdf" || IsExcelExtension(extension))
            {
                return true;
            }

            for (int i = 0; i < TextExtensions.Length; i++)
            {
                if (string.Equals(TextExtensions[i], extension, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsExcelExtension(string extension)
        {
            return extension == ".xlsx" || extension == ".xlsm" || extension == ".xls" || extension == ".xlsb";
        }

        private static string BuildFileExcerpt(string filePath, int maxChars)
        {
            string extension = Path.GetExtension(filePath).ToLowerInvariant();

            if (extension == ".pdf")
            {
                return ReadPdfExcerpt(filePath, maxChars);
            }

            if (IsExcelExtension(extension))
            {
                return ReadExcelExcerpt(filePath, maxChars);
            }

            return ReadTextExcerpt(filePath, maxChars);
        }

        private static string BuildFileMetadata(string filePath)
        {
            StringBuilder builder = new StringBuilder();

            try
            {
                FileInfo info = new FileInfo(filePath);

                if (info.Exists)
                {
                    builder.Append(FormatSize(info.Length));
                    builder.Append("，");
                    builder.Append(info.LastWriteTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
                }
            }
            catch (Exception)
            {
                // 文件刚被删除 / 无权访问：只显示文件名
            }

            return builder.ToString();
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024L)
            {
                return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            }

            double kb = bytes / 1024.0;

            if (kb < 1024.0)
            {
                return kb.ToString("0.#", CultureInfo.InvariantCulture) + " KB";
            }

            double mb = kb / 1024.0;

            if (mb < 1024.0)
            {
                return mb.ToString("0.#", CultureInfo.InvariantCulture) + " MB";
            }

            return (mb / 1024.0).ToString("0.##", CultureInfo.InvariantCulture) + " GB";
        }

        private static string ReadTextExcerpt(string filePath, int maxChars)
        {
            // 和 MemberPartCatalog 读文本的策略一致：严格 UTF-8 失败时按 Shift-JIS，再退回系统默认编码
            try
            {
                return NormalizeExcerpt(ReadWithEncoding(filePath, new UTF8Encoding(false, true), maxChars));
            }
            catch (DecoderFallbackException)
            {
                // 不是 UTF-8 → 换 Shift-JIS 再试
            }

            try
            {
                return NormalizeExcerpt(ReadWithEncoding(filePath, Encoding.GetEncoding(932), maxChars));
            }
            catch (ArgumentException)
            {
                // 没有 Shift-JIS 代码页 → 用系统默认编码
            }
            catch (NotSupportedException)
            {
                // 同上
            }

            return NormalizeExcerpt(ReadWithEncoding(filePath, Encoding.Default, maxChars));
        }

        private static string ReadWithEncoding(string filePath, Encoding encoding, int maxChars)
        {
            if (maxChars <= 0)
            {
                return string.Empty;
            }

            using (StreamReader reader = new StreamReader(filePath, encoding, true))
            {
                char[] buffer = new char[maxChars];
                int read = 0;

                while (read < buffer.Length)
                {
                    int count = reader.Read(buffer, read, buffer.Length - read);

                    if (count <= 0)
                    {
                        break;
                    }

                    read += count;
                }

                string text = new string(buffer, 0, read);

                if (read == buffer.Length && reader.Peek() >= 0)
                {
                    text += "\n（内容过长，已截断）";
                }

                return text;
            }
        }

        private static string NormalizeExcerpt(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            return text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        }

        private static string ReadPdfExcerpt(string filePath, int maxChars)
        {
            StringBuilder builder = new StringBuilder();

            using (PdfDocument document = PdfDocument.Open(filePath))
            {
                int pageCount = Math.Min(document.NumberOfPages, MaxPdfPages);

                for (int pageNumber = 1; pageNumber <= pageCount; pageNumber++)
                {
                    Page page = document.GetPage(pageNumber);
                    string pageText = page.Text ?? string.Empty;
                    pageText = pageText.Trim();

                    if (pageText.Length == 0)
                    {
                        continue;
                    }

                    builder.Append("--- 第 ")
                        .Append(pageNumber.ToString(CultureInfo.InvariantCulture))
                        .AppendLine(" 页 ---");
                    builder.AppendLine(pageText);

                    if (builder.Length >= maxChars)
                    {
                        break;
                    }
                }

                if (document.NumberOfPages > pageCount)
                {
                    builder.Append("（PDF 共 ")
                        .Append(document.NumberOfPages.ToString(CultureInfo.InvariantCulture))
                        .Append(" 页，这里只摘录前 ")
                        .Append(pageCount.ToString(CultureInfo.InvariantCulture))
                        .AppendLine(" 页）");
                }
            }

            string result = NormalizeExcerpt(builder.ToString());

            if (result.Length == 0)
            {
                return "（未提取到文字，可能是扫描图片或只含图形）";
            }

            return Truncate(result, maxChars, "\n（内容过长，已截断）");
        }

        private static string ReadExcelExcerpt(string filePath, int maxChars)
        {
            List<string> notes = new List<string>();
            List<string[]> rows = XlsxSheetReader.ReadFirstSheet(filePath, notes);
            StringBuilder builder = new StringBuilder();
            int rowCount = Math.Min(rows.Count, MaxExcelRows);

            for (int rowIndex = 0; rowIndex < rowCount; rowIndex++)
            {
                string[] row = rows[rowIndex];

                if (row == null)
                {
                    continue;
                }

                string line = JoinRow(row);

                if (line.Trim().Length == 0)
                {
                    continue;
                }

                builder.AppendLine(line);

                if (builder.Length >= maxChars)
                {
                    break;
                }
            }

            if (rows.Count > rowCount)
            {
                builder.Append("（工作表共 ")
                    .Append(rows.Count.ToString(CultureInfo.InvariantCulture))
                    .Append(" 行，这里只摘录前 ")
                    .Append(rowCount.ToString(CultureInfo.InvariantCulture))
                    .AppendLine(" 行）");
            }

            string result = builder.ToString().Trim();

            if (result.Length == 0)
            {
                return "（工作表为空或未读取到内容）";
            }

            if (result.Length > maxChars)
            {
                result = Truncate(result, maxChars, "\n（内容过长，已截断）");
            }

            return result;
        }

        private static string JoinRow(string[] row)
        {
            StringBuilder builder = new StringBuilder();
            int columnCount = Math.Min(row.Length, MaxExcelColumns);

            for (int i = 0; i < columnCount; i++)
            {
                if (i > 0)
                {
                    builder.Append('\t');
                }

                string cell = row[i] ?? string.Empty;
                builder.Append(cell.Replace("\r", " ").Replace("\n", " ").Trim());
            }

            if (row.Length > columnCount)
            {
                builder.Append("\t…");
            }

            return builder.ToString();
        }

        private static string Truncate(string text, int maxChars, string suffix)
        {
            if (string.IsNullOrEmpty(text) || maxChars <= 0)
            {
                return string.Empty;
            }

            if (text.Length <= maxChars)
            {
                return text;
            }

            string marker = suffix ?? string.Empty;
            int cut = Math.Max(0, maxChars - marker.Length);

            return text.Substring(0, cut) + marker;
        }

        private static string Shorten(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            string singleLine = text.Replace("\r", " ").Replace("\n", " ").Trim();

            return singleLine.Length <= maxChars ? singleLine : singleLine.Substring(0, maxChars) + "…";
        }
    }
}
