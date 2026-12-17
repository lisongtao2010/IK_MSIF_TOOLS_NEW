using System;
using System.Collections.Generic;
using System.Windows.Forms;
using MSIFAITOOLS.Services;

namespace MSIFAITOOLS
{
    static class Program
    {
        /// <summary>
        /// 应用程序的主入口点。
        /// </summary>
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 中日双语：先读上次保存的界面语言（%APPDATA%\MSIFAITOOLS\ui-language.json，
            // 环境变量 MSIF_UI_LANGUAGE 优先），主画面构造时再按它刷一遍全部文字
            UiText.LoadSaved();

            PrepareMemberPartDatabase();
            PrepareMemberNameMapping();
            PreparePdfRenderer();

            Form1 mainForm = new Form1();

            // 悬浮的「AI 机器人」小图标（无边框圆形窗口，始终显示在最前端）：
            // 单击 = 把主画面还原并放到最前，按住可拖到屏幕任意位置（见 AiRobotButtonForm）。
            // 只是快捷入口：创建失败也不影响主画面启动；主画面关闭时它自己跟着关闭。
            AiRobotButtonForm robotButton = null;

            try
            {
                robotButton = new AiRobotButtonForm(mainForm);
                robotButton.Show();
            }
            catch (Exception)
            {
                // 图标只是快捷入口：创建失败就当作没有，主画面照常启动
                if (robotButton != null)
                {
                    try
                    {
                        robotButton.Dispose();
                    }
                    catch (Exception)
                    {
                        // 释放失败也不必处理（进程里残留一个不可见的窗口对象）
                    }

                    robotButton = null;
                }
            }

            try
            {
                Application.Run(mainForm);
            }
            finally
            {
                if (robotButton != null && !robotButton.IsDisposed)
                {
                    robotButton.Dispose();
                }
            }
        }

        /// <summary>
        /// 定位并自检 PDF 预览用的原生库（pdfium.dll）。
        /// <para>
        /// 必须在任何 PdfiumViewer 调用之前执行：PdfiumViewer 2.13.0 的 <c>PdfLibrary</c> 初始化 /
        /// 终结时要调原生 <c>FPDF_AddRef</c> / <c>FPDF_Release</c>，它自己只按「exe 目录\x64\Pdfium.dll」
        /// 找，找不到就按名字让 Windows 去别处搜（PATH / System32 里别的 pdfium.dll），
        /// 版本不匹配时预览直接报「找不到入口点 FPDF_Release」。
        /// </para>
        /// <para>
        /// 失败不影响启动：只是 PDF 预览不可用，原因由 <see cref="PdfiumRuntime.Diagnostic"/>
        /// 写进主画面运行日志（见 <c>Form1.ShowPdfiumInfo</c>）。
        /// </para>
        /// </summary>
        private static void PreparePdfRenderer()
        {
            try
            {
                PdfiumRuntime.EnsureReady();
            }
            catch (Exception)
            {
                // 自检本身出问题也不影响启动（预览时会再检查一次并给出提示）
            }
        }

        /// <summary>
        /// 程序启动时把「部材名置换表」（SQL Server 的表 <c>genpin.dbo.T_M_MergeName</c>）整表读进内存
        /// （<see cref="MemberNameReplacementCatalog.Preload"/>）：之后分析（自动取得部材名的时点）的部材名置换、
        /// 「选择部材名」窗口的推荐项都只查内存，不再连数据库。
        /// （画面【保存】不置换 —— 见 <see cref="PartBasicInfo.SetMemberNameFromInput"/>。）
        /// <para>
        /// 连不上也不影响启动：置换表为空 → 部材名原样保留，原因记在
        /// <see cref="MemberNameReplacementCatalog.LastError"/>；主画面打开时会再补读一次
        /// （<see cref="MemberNameReplacementCatalog.EnsurePreloaded"/>），【部材名面板】点【重新载入】也可再试。
        /// </para>
        /// </summary>
        private static void PrepareMemberNameMapping()
        {
            try
            {
                MemberNameReplacementCatalog.Preload();
            }
            catch (Exception)
            {
                // 预读本身出问题也不影响启动（主画面打开时会再补读一次）
            }
        }

        /// <summary>
        /// 准备部材部品マスタ 的 SQLite 数据库（默认 <c>D:\MSIFDB\MSIF_MemberParts.db</c>）：
        /// 第一次启动时把 <c>部材部品\部材部品.csv</c> 导入「部材部品」表，之后只读数据库。
        /// 失败不影响启动（【AI 分析】时会再试一次，并把原因写进日志）。
        /// </summary>
        private static void PrepareMemberPartDatabase()
        {
            try
            {
                MemberPartCatalogLoader.LoadFor(null, new List<string>());
            }
            catch (Exception)
            {
                // 数据库 / CSV 都不可用时【AI 分析】只用图纸上的文字，这里静默跳过
            }
        }
    }
}

