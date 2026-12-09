using System;
using System.Collections.Generic;

namespace MSIFAITOOLS.Services
{
    /// <summary>
    /// 「部品コード」里 R / L 成对写法（<c>XXXR/L</c> / <c>XXXL/R</c>）的分割：
    /// <b>1 行 → 2 行</b>（<c>XXXR</c> 与 <c>XXXL</c>），其余各列原样复制。
    ///
    /// <para>
    /// <b>用在哪</b>：部品基本信息画面「一览表示」时（<c>PartBasicInfoForm.LoadParts</c>）——
    /// 图纸 / 表里左右各一件的部品，部品コード 常写成一个 <c>ABCR/L</c>，
    /// 但登录 / 部材 mapping / 保存 Excel 都应该按左右两条走，所以<b>打开画面就拆成两条显示</b>；
    /// 点【保存】后数据库里也是两条（第 2 条的番号接在该図番最大番号之后）。
    /// 拆出来的两条部品コード 已经不再是 R/L 写法，所以重新打开画面不会再拆一次。
    /// </para>
    ///
    /// <para>
    /// <b>规则</b>：
    /// <list type="bullet">
    ///   <item>只认「斜杠左边最后一个字符是 R / L、斜杠右边正好是<b>另一个</b> R / L」的写法：
    ///     <c>ABCR/L</c>、<c>ABCL/R</c>、<c>ABCR／L</c>（全角斜杠）、<c>ABCR / L</c>（带空白）都拆；
    ///     其它写法不拆 —— <c>ABC/R</c>（左边没有 R / L）、<c>ABCR/LL</c>（右边两个字母）、
    ///     <c>ABCR/R</c>（左右同值，拆出来会与唯一索引 図番 + 页码 + 番号 + 部品コード 撞车）；</item>
    ///   <item>拆出来的<b>顺序 = 原字符串里的顺序</b>：<c>ABCR/L</c> → <c>ABCR</c> 先、<c>ABCL</c> 后；
    ///     <c>ABCL/R</c> → <c>ABCL</c> 先、<c>ABCR</c> 后；</item>
    ///   <item>第 1 条沿用原「番号」，第 2 条 = 该図番已有的最大番号 + 1（与画面【追加行】同一套编号规则）；</item>
    ///   <item>其余各列（部品名 / 部材名 / 区分 / 数量 / 切断寸法 / H・W 上下限 / 使い分け / 特注 …）
    ///     <b>原样复制</b> —— <b>数量不折半</b>（左右各一份，按图纸原样），需要改的在画面上手工改；</item>
    ///   <item>「备注」里记一条 <c>R/L分割：ABCR/L</c>（原来的部品コード 留档；
    ///     重复执行时不会重复追加，见 <see cref="BuildRemark"/>）。</item>
    /// </list>
    /// </para>
    /// </summary>
    internal static class PartCodePairSplitter
    {
        /// <summary>备注里「R/L 分割」的前缀（后面接原来的部品コード）。</summary>
        public const string RemarkPrefix = "R/L分割：";

        /// <summary>认的斜杠：半角 <c>/</c> 与全角 <c>／</c>（日文环境常打成全角）。</summary>
        private static readonly char[] SlashChars = new char[] { '/', '／' };

        /// <summary>
        /// 把明细里「部品コード = XXXR/L / XXXL/R」的行拆成 2 行（其余行原样保留、顺序不变）。
        /// </summary>
        /// <param name="parts">该図番的全部部品明细（<see cref="PartBasicInfoRepository.Query"/> 的结果）。</param>
        /// <returns>
        /// 拆分后的行（<paramref name="parts"/> 为 <c>null</c> / 空时返回空列表；拆出来的行紧跟在原行后面）。
        /// </returns>
        public static IList<PartBasicInfo> Split(IList<PartBasicInfo> parts)
        {
            if (parts == null || parts.Count == 0)
            {
                return new List<PartBasicInfo>();
            }

            List<PartBasicInfo> rows = new List<PartBasicInfo>(parts.Count);
            // 第 2 条用「该図番已有的最大番号 + 1」起连续编号（与画面【追加行】一致，不会重号）
            int nextNumber = ResolveNextNumber(parts);

            foreach (PartBasicInfo part in parts)
            {
                if (part == null)
                {
                    continue;
                }

                string firstCode;
                string secondCode;

                if (!TryParse(part.PartCode, out firstCode, out secondCode))
                {
                    rows.Add(part);
                    continue;
                }

                string remark = BuildRemark(part.Remark, part.PartCode);

                rows.Add(Clone(part, part.Number, firstCode, remark));
                rows.Add(Clone(part, nextNumber, secondCode, remark));

                nextNumber++;
            }

            return rows;
        }

        /// <summary>
        /// 判断「部品コード」是不是 R / L 成对写法，是的话给出拆开的两个值。
        /// </summary>
        /// <param name="partCode">部品コード（可为 <c>null</c> / 空）。</param>
        /// <param name="firstCode">第 1 条（= 原字符串里斜杠左边那个；不是 R/L 写法时为空串）。</param>
        /// <param name="secondCode">第 2 条（= 原字符串里斜杠右边那个；不是 R/L 写法时为空串）。</param>
        /// <returns>true = 需要拆成 2 行。</returns>
        public static bool TryParse(string partCode, out string firstCode, out string secondCode)
        {
            firstCode = string.Empty;
            secondCode = string.Empty;

            string code = (partCode ?? string.Empty).Trim();

            // 最短也要「X」+「R/L」= 3 个字符（<c>R/L</c> 本身也拆成 R 与 L）
            if (code.Length < 3)
            {
                return false;
            }

            int slash = code.LastIndexOfAny(SlashChars);

            // 斜杠必须在中间（左边是「XXXR」、右边是「L」）
            if (slash <= 0 || slash >= code.Length - 1)
            {
                return false;
            }

            string left = code.Substring(0, slash).TrimEnd();
            string right = code.Substring(slash + 1).Trim();

            if (left.Length == 0 || right.Length != 1)
            {
                return false;
            }

            char leftLetter = left[left.Length - 1];
            char rightLetter = right[0];

            if (!IsPairLetter(leftLetter) || !IsPairLetter(rightLetter))
            {
                return false;
            }

            // 左右同值（ABCR/R）不拆：拆出来是一模一样的行，会与唯一索引 図番 + 页码 + 番号 + 部品コード 冲突
            if (char.ToUpperInvariant(leftLetter) == char.ToUpperInvariant(rightLetter))
            {
                return false;
            }

            // 基础部品コード = 去掉最后那个 R / L（<c>ABCR/L</c> → <c>ABC</c>）
            string baseCode = left.Substring(0, left.Length - 1);

            // 大小写 / 全角都按原字符保留（ABCR/L → ABCR + ABCL，全角 Ｒ/Ｌ 也原样）
            firstCode = baseCode + leftLetter;
            secondCode = baseCode + rightLetter;

            return true;
        }

        /// <summary>是否为 R / L（半角大小写 + 全角大小写）。</summary>
        private static bool IsPairLetter(char value)
        {
            return value == 'R' || value == 'r' || value == 'L' || value == 'l' ||
                value == 'Ｒ' || value == 'ｒ' || value == 'Ｌ' || value == 'ｌ';
        }

        /// <summary>该図番已有的最大「番号」+ 1（没有行时返回 1）。</summary>
        private static int ResolveNextNumber(IList<PartBasicInfo> parts)
        {
            int max = 0;

            foreach (PartBasicInfo part in parts)
            {
                if (part != null && part.Number > max)
                {
                    max = part.Number;
                }
            }

            return max + 1;
        }

        /// <summary>
        /// 复制一行并换掉「番号 / 部品コード / 备注」——
        /// <see cref="PartBasicInfo"/> 的部品コード 只有构造函数能设，所以拆条时必须重建对象。
        /// 部材名用 <see cref="PartBasicInfo.SetMemberNameFromStore"/> 原样复制（不再走置换表：
        /// 库里存的就是置换后的值，同 <see cref="CmdCalloutPartSplitter"/> 的 Clone）。
        /// </summary>
        private static PartBasicInfo Clone(PartBasicInfo source, int number, string partCode, string remark)
        {
            PartBasicInfo clone = new PartBasicInfo(source.DrawingNo, source.Page, number, source.PartName,
                source.PartDrawingNo, source.FrameKind, source.Quantity, source.BasicSize, source.CutSize,
                partCode);

            clone.VerifyStatus = source.VerifyStatus;
            clone.SetMemberNameFromStore(source.MemberName);
            clone.MemberNameAiSuggestion = source.MemberNameAiSuggestion;
            clone.HeightMin = source.HeightMin;
            clone.HeightMax = source.HeightMax;
            clone.WidthMin = source.WidthMin;
            clone.WidthMax = source.WidthMax;
            clone.UsageKind = source.UsageKind;
            clone.SpecialNote = source.SpecialNote;
            clone.Remark = remark;
            clone.SourceKind = source.SourceKind;
            clone.SourceTag = source.SourceTag;
            clone.SourceFile = source.SourceFile;
            clone.PdfFile = source.PdfFile;
            clone.LoginTime = source.LoginTime;

            return clone;
        }

        /// <summary>
        /// 备注追加分割标记：<c>R/L分割：ABCR/L</c>（原备注非空时用 <c>；</c> 接在后面）。
        /// 已经记过同一条时原样返回（重复拆同一行不会越加越长）。
        /// </summary>
        private static string BuildRemark(string remark, string originalPartCode)
        {
            string existing = (remark ?? string.Empty).Trim();
            string mark = RemarkPrefix + (originalPartCode ?? string.Empty).Trim();

            if (existing.Length == 0)
            {
                return mark;
            }

            if (existing.IndexOf(mark, StringComparison.Ordinal) >= 0)
            {
                return existing;
            }

            return existing + "；" + mark;
        }
    }
}
