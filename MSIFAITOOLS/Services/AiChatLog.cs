using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MSIFAITOOLS.Services
{
    /// <summary>
    /// 「AI 文件助手」的调用日志：每次提问 / 成功 / 失败 / 取消都记一行，方便事后排查
    /// （回答不对、超时、余额不足、老是重试…）。
    /// <para>
    /// <b>写在哪</b>：当前文件夹有 <c>AiAppData</c> 时写 <c>AiAppData\ai_log.txt</c>
    /// （跟解析结果放一起，用户找得到）；没有时写 <c>%LOCALAPPDATA%\MSIFAITOOLS\ai_log.txt</c>。
    /// </para>
    /// <para>
    /// <b>不记什么</b>：不记提问正文、不记回答正文、不记 API Key —— 只记长度、耗时、
    /// token 数、模型名、失败原因（失败原因里如果出现密钥会被打码）。日志只保留最近
    /// <see cref="MaxLines"/> 行，超出时从头裁掉，不会无限增长。
    /// </para>
    /// </summary>
    internal static class AiChatLog
    {
        /// <summary>日志文件名。</summary>
        public const string FileName = "ai_log.txt";

        /// <summary>保留的最大行数（超出时裁掉最早的行）。</summary>
        public const int MaxLines = 300;

        private static readonly object SyncRoot = new object();

        /// <summary>当前文件夹里 AiAppData 目录的路径；没设置时用 LocalAppData。</summary>
        private static string _aiAppDataFolder = string.Empty;

        /// <summary>告诉日志「当前对话对象是哪個文件夹」（换文件夹时更新）。</summary>
        public static void SetFolder(string folderPath)
        {
            string folder = (folderPath ?? string.Empty).Trim();
            string aiAppData = folder.Length == 0 ? string.Empty : Path.Combine(folder, "AiAppData");
            _aiAppDataFolder = Directory.Exists(aiAppData) ? aiAppData : string.Empty;
        }

        /// <summary>日志文件的完整路径（不存在目录时返回空字符串）。</summary>
        public static string CurrentLogPath
        {
            get
            {
                string folder = _aiAppDataFolder;

                if (folder.Length == 0 || !Directory.Exists(folder))
                {
                    folder = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MSIFAITOOLS");
                }

                if (folder.Length == 0)
                {
                    return string.Empty;
                }

                return Path.Combine(folder, FileName);
            }
        }

        /// <summary>记一行（自动加时间戳前缀）。失败时静默忽略，日志不能影响正常对话。</summary>
        public static void Write(string line)
        {
            if (string.IsNullOrEmpty(line))
            {
                return;
            }

            try
            {
                string path = CurrentLogPath;

                if (path.Length == 0)
                {
                    return;
                }

                string directory = Path.GetDirectoryName(path);

                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                string text = "[" + stamp + "] " + line.Replace("\r", " ").Replace("\n", " ");

                lock (SyncRoot)
                {
                    List<string> lines = new List<string>();

                    if (File.Exists(path))
                    {
                        try
                        {
                            lines.AddRange(File.ReadAllLines(path, Encoding.UTF8));
                        }
                        catch (IOException)
                        {
                            // 读不了就从头开始（下次还会写进去）
                        }
                    }

                    lines.Add(text);

                    int skip = Math.Max(0, lines.Count - MaxLines);

                    using (StreamWriter writer = new StreamWriter(path, false, new UTF8Encoding(false)))
                    {
                        for (int i = skip; i < lines.Count; i++)
                        {
                            writer.WriteLine(lines[i]);
                        }
                    }
                }
            }
            catch (Exception)
            {
                // 日志写不进去（只读目录 / 磁盘满）不影响对话本身
            }
        }

        /// <summary>把可能出现在错误消息里的密钥打码（保留前 4 位，其它换成 *）。</summary>
        public static string MaskSecret(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length < 8)
            {
                return text ?? string.Empty;
            }

            // 只处理「像密钥」的连续串（长度 >= 16 且不含空白）
            StringBuilder result = new StringBuilder();
            StringBuilder token = new StringBuilder();

            foreach (char ch in text)
            {
                if (char.IsWhiteSpace(ch) || ch == '：' || ch == '，' || ch == '；' || ch == '|')
                {
                    result.Append(MaskToken(token.ToString()));
                    token.Length = 0;
                    result.Append(ch);
                }
                else
                {
                    token.Append(ch);
                }
            }

            result.Append(MaskToken(token.ToString()));

            return result.ToString();
        }

        private static string MaskToken(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length < 16)
            {
                return value ?? string.Empty;
            }

            return value.Substring(0, 4) + new string('*', 8) + "（已打码）";
        }
    }
}
