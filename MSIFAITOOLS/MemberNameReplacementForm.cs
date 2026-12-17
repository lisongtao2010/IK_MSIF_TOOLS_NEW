using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using MSIFAITOOLS.Services;

namespace MSIFAITOOLS
{
    /// <summary>
    /// 「部材名面板」（部材名置换表・参照専用）：SQL Server 表 <c>genpin.dbo.T_M_MergeName</c> 的一览。
    ///
    /// <para>
    /// 表里配的是「表示部材名 <c>MsifDevName</c>（图纸 / <c>parts_info.json</c> 上取得的词）
    /// → 原部材名 <c>GenpinName</c>（genpin 主档的叫法）」，
    /// 程序启动时整表预读进内存（<see cref="MemberNameReplacementCatalog.Preload"/>），
    /// 之后【CMD 分析】第 1 / 2 / 3 步等<b>自动取得部材名</b>时写进「部材名」的值会按这张表置换
    /// （<see cref="MemberNameReplacementCatalog"/>）；
    /// 「选择部材名」窗口的<b>表示部材名 候补</b>（<c>MsifDevName</c>）也来自这张表
    /// （<see cref="MemberNameReplacementCatalog.GetDisplayNames"/>，不会给出原部材名）；
    /// <b>画面【保存】不置换</b>（用户填 / 选的是什么就登录什么，见 <c>PartBasicInfo.SetMemberNameFromInput</c>）。
    /// </para>
    ///
    /// <para>
    /// <b>本画面只读</b>：<c>T_M_MergeName</c> 由 genpin 侧维护（有 <c>DeleteFlg</c> / <c>UpdateBy</c> 等管理列），
    /// 这里只显示有效行（<c>DeleteFlg = 0</c>），要改请到维护方系统改，改完后点【重新载入】。
    /// 连接信息（接続先 / ポート / DB 名 / ID / PASS）由【连接设置】按钮维护
    /// （<see cref="MemberMappingDbSettingsForm"/>），下方灰色小字显示实际连接的目标。
    /// </para>
    /// </summary>
    public partial class MemberNameReplacementForm : Form
    {
        /// <summary>连接目标 / 条数那行文字的正常颜色。</summary>
        private static readonly Color NormalColor = Color.FromArgb(108, 117, 125);

        /// <summary>数据库打不开时的提示颜色。</summary>
        private static readonly Color FailedColor = Color.FromArgb(198, 40, 40);

        public MemberNameReplacementForm()
        {
            InitializeComponent();

            // 按钮 / 列头等文字的中日切换（见 Services\UiLocalization.cs）
            UiLocalization.Attach(this);

            LoadRows();
        }

        // ───────────── 连接目标行自动换行（见 LayoutDatabaseNote） ─────────────

        /// <summary>连接目标行（<see cref="lblDatabase"/>）的设计器基线高度。</summary>
        private int _dbNoteBaseHeight;

        /// <summary>连接目标行（<see cref="lblDatabase"/>）的设计器基线 Top。</summary>
        private int _dbNoteBaseTop;

        /// <summary>窗口客户区的设计器基线高度。</summary>
        private int _baseClientHeight;

        /// <summary>当前已经加给连接目标行的额外高度（语言来回切换时按增量增减）。</summary>
        private int _dbNoteExtra;

        /// <summary>基线是否已经记过（DPI 缩放完成后的第一次排版时记）。</summary>
        private bool _layoutBaselineReady;

        /// <summary>
        /// 窗口首次显示前（此时 DPI 缩放已完成）按当前文字排一次连接目标行。
        /// </summary>
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            // 语言切换时本处理器要排在 UiLocalization.Attach（构造里挂的）之后：
            // 先用新语言把文字刷完，再按新文字量换行高度
            UiText.LanguageChanged += UiText_LanguageChanged;
            LayoutDatabaseNote();
        }

        /// <summary>窗口关闭时解除语言切换的挂接。</summary>
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            UiText.LanguageChanged -= UiText_LanguageChanged;

            base.OnFormClosed(e);
        }

        /// <summary>界面语言切换了：UiLocalization 已把文字刷成新语言，这里按新文字重排。</summary>
        private void UiText_LanguageChanged(object sender, EventArgs e)
        {
            LayoutDatabaseNote();
        }

        /// <summary>
        /// 连接目标行（<see cref="lblDatabase"/>）按<b>实际文字换行后的高度</b>撑开：
        /// 连接失败时那行很长（日语下超过 716px 会折成 2 行），固定的 26px 会把第 2 行裁掉。
        /// <para>
        /// 这行与下面的按钮都是 <c>Anchor = Bottom</c>：先把窗口客户区加高（锚定会自动把按钮 /
        /// 表格下边走位），再把本行的上边钉回基线、向下加高，正好贴在按钮上方。
        /// 中文 / 日语来回切换时按<b>增量</b>增减（基线在 DPI 缩放后的第一次排版时记下），
        /// 不会越撑越高。构造里（句柄还没建）不排版：此时 DPI 缩放还没做，等 <see cref="OnLoad"/> 统一排。
        /// </para>
        /// </summary>
        private void LayoutDatabaseNote()
        {
            if (!IsHandleCreated || lblDatabase == null)
            {
                return;
            }

            if (!_layoutBaselineReady)
            {
                _layoutBaselineReady = true;
                _dbNoteBaseHeight = lblDatabase.Height;
                _dbNoteBaseTop = lblDatabase.Top;
                _baseClientHeight = ClientSize.Height;
            }

            // 按当前宽度量出换行后的高度（Label 在 AutoSize = false 时自动换行）
            int extra = Math.Max(0,
                lblDatabase.GetPreferredSize(new Size(lblDatabase.Width, 0)).Height - _dbNoteBaseHeight);

            if (extra == _dbNoteExtra)
            {
                return;
            }

            _dbNoteExtra = extra;

            // 先改窗口高度：Anchor = Bottom 的按钮 / 表格自动跟着走位
            ClientSize = new Size(ClientSize.Width, _baseClientHeight + extra);

            // 再把本行的上边钉回基线、向下加高（底边贴住下移后的按钮上方）
            lblDatabase.Top = _dbNoteBaseTop;
            lblDatabase.Height = _dbNoteBaseHeight + extra;
        }

        /// <summary>
        /// 设置连接目标行文字并按新文字重排高度（<paramref name="chineseText"/> 传中文原文，
        /// 由 <see cref="UiLocalization.SetText"/> 记下供中日切换时重新翻译）。
        /// </summary>
        private void SetDatabaseNote(string chineseText, Color color)
        {
            UiLocalization.SetText(lblDatabase, chineseText);
            lblDatabase.ForeColor = color;
            LayoutDatabaseNote();
        }

        /// <summary>
        /// 从 SQL Server 表 <c>T_M_MergeName</c> 读全部有效行（<c>DeleteFlg = 0</c>）填进表格
        /// （读失败只显示在下方那行，不弹窗）。
        /// </summary>
        private void LoadRows()
        {
            dgvMap.Rows.Clear();

            string target = MemberNameReplacementRepository.DescribeTarget();
            IList<MemberNameReplacement> rows;

            try
            {
                using (MemberNameReplacementRepository repository = new MemberNameReplacementRepository())
                {
                    target = repository.TargetDescription;

                    if (!repository.TableExists())
                    {
                        SetDatabaseNote("连接：" + target +
                            "（库里没有这张表，请确认 DB 名 / 表名）", FailedColor);

                        return;
                    }

                    rows = repository.Query();
                }
            }
            catch (Exception ex)
            {
                SetDatabaseNote("连接：" + target + "（连接失败：" + ex.Message +
                    "，可点【连接设置】确认接続先 / ID / PASS）", FailedColor);

                return;
            }

            foreach (MemberNameReplacement row in rows)
            {
                dgvMap.Rows.Add(row.Classification, row.Source, row.Target);
            }

            SetDatabaseNote("连接：" + target + "（有效 " + rows.Count + " 条）", NormalColor);

            // 画面显示的就是库里的最新内容 → 内存里的置换表也刷新成一致（分析时立即生效）
            MemberNameReplacementCatalog.Reload();
        }

        /// <summary>【重新载入】：重新从数据库读（同时刷新内存里的置换表）。</summary>
        private void BtnReload_Click(object sender, EventArgs e)
        {
            LoadRows();
        }

        /// <summary>
        /// 【连接设置】：打开连接信息维护画面（接続先 / ポート / DB 名 / ID / PASS），
        /// 保存后按新连接重新读表。
        /// </summary>
        private void BtnConnection_Click(object sender, EventArgs e)
        {
            using (MemberMappingDbSettingsForm form = new MemberMappingDbSettingsForm())
            {
                if (form.ShowDialog(this) != DialogResult.OK)
                {
                    return;
                }
            }

            LoadRows();
        }

        /// <summary>【关闭】。</summary>
        private void BtnClose_Click(object sender, EventArgs e)
        {
            Close();
        }
    }
}
