# 第三方组件与许可证说明（THIRD-PARTY NOTICES）

> 适用：`MSIFAITOOLS` 发布包（含 `CadPartSplitter` 子程序）。
> **本文件由 `Tools\Publish-Signed.ps1` 自动复制到发布包根目录**，与 `THIRD-PARTY-LICENSES.txt` 一起随包分发。
>
> 为什么必须有这份文件：`PDFium`（BSD-3-Clause）、`PdfiumViewer` / `UglyToad.PdfPig` /
> `OpenCvSharp`（Apache-2.0）、`ExcelDataReader`（MIT）等许可证都要求
> 「**以二进制形式再分发时，随附版权声明与许可证文本**」。
> 本文件（组件清单 + MIT / BSD 全文）+ 同目录的 `THIRD-PARTY-LICENSES.txt`
> （= `CadPartSplitter\LICENSE`，含 Apache-2.0、libpng、LibTIFF、FreeType 等全文）
> 即为履行该义务的凭据。删掉它们再分发，属于违反上述许可证的形式要求。

---

## 1. 组件清单

### 1.1 主程序 `MSIFAITOOLS.exe`

| 组件 | 版本 | 许可证 | 版权 / 来源 | 随包文件 |
| --- | --- | --- | --- | --- |
| PDFium | 2018.4.8.256（NuGet `PdfiumViewer.Native.x86_64.v8-xfa`） | BSD-3-Clause | Copyright 2014 The PDFium Authors<br>https://pdfium.googlesource.com/pdfium | `x64\pdfium.dll` |
| PdfiumViewer | 2.13.0 | Apache-2.0 | Pieter van Ginkel<br>https://github.com/pvginkel/PdfiumViewer | `PdfiumViewer.dll`、`nl\PdfiumViewer.resources.dll` |
| UglyToad.PdfPig（NuGet `PdfPig`） | 0.1.16 | Apache-2.0 | UglyToad（Eliot Jones）<br>https://github.com/UglyToad/PdfPig | `UglyToad.PdfPig*.dll`（7 个） |
| System.Data.SQLite.Core | 1.0.119 | SQLite 内核：Public Domain（作者声明放弃版权）；托管层同上 | SQLite Consortium / D. Richard Hipp<br>https://system.data.sqlite.org | `System.Data.SQLite.dll`、`x64\SQLite.Interop.dll` |
| ExcelDataReader | 3.6.0 | MIT | https://github.com/ExcelDataReader/ExcelDataReader | `ExcelDataReader.dll` |
| NPOI | 2.6.2 | Apache-2.0 | Nissl Lab / NPOI Contributors<br>https://github.com/nissl-lab/npoi | `NPOI.Core.dll`、`NPOI.OOXML.dll`、`NPOI.OpenXml4Net.dll`、`NPOI.OpenXmlFormats.dll` |
| SixLabors.Fonts / SixLabors.ImageSharp（NPOI 的依赖） | 1.0.x / 2.1.x | Apache-2.0 | Six Labors<br>https://github.com/SixLabors | `SixLabors.Fonts.dll`、`SixLabors.ImageSharp.dll` |
| BouncyCastle.Cryptography / SharpZipLib / MathNet.Numerics / Enums.NET / Microsoft.IO.RecyclableMemoryStream / System.Configuration.ConfigurationManager / System.Security.Cryptography.Xml（NPOI 的依赖） | — | MIT | 各自作者（见 NuGet 包页面） | `BouncyCastle.Cryptography.dll`、`ICSharpCode.SharpZipLib.dll`、`MathNet.Numerics.dll`、`Enums.NET.dll`、`Microsoft.IO.RecyclableMemoryStream.dll`、`System.Configuration.ConfigurationManager.dll`、`System.Security.Cryptography.Xml.dll` |

### 1.2 子程序 `CadPartSplitter\CadPartSplitter.exe`

| 组件 | 版本 | 许可证 | 版权 / 来源 | 随包文件 |
| --- | --- | --- | --- | --- |
| OpenCvSharp4 | 4.10.0.20240616 | Apache-2.0 | shimat<br>https://github.com/shimat/opencvsharp | `OpenCvSharp.dll` |
| OpenCV（OpenCvSharp4.runtime.win 内含） | 4.10.0 | Apache-2.0（4.x 起） | https://opencv.org | `OpenCvSharpExtern.dll` |
| Docnet.Core | 2.6.0 | MIT | GowenGit<br>https://github.com/GowenGit/docnet | `Docnet.Core.dll` |
| PDFium（Docnet 内含） | — | BSD-3-Clause | Copyright 2014 The PDFium Authors | `pdfium.dll` |
| UglyToad.PdfPig（NuGet `PdfPig`） | 0.1.9 | Apache-2.0 | https://github.com/UglyToad/PdfPig | `UglyToad.PdfPig*.dll` |
| ExcelDataReader | 3.6.0 | MIT | https://github.com/ExcelDataReader/ExcelDataReader | `ExcelDataReader.dll` |

### 1.3 由上述 NuGet 包带进来的 .NET 支持库（均为 MIT）

| 组件 | 许可证 | 版权 |
| --- | --- | --- |
| System.Buffers / System.Memory / System.Numerics.Vectors / System.Runtime.CompilerServices.Unsafe / System.ValueTuple / Microsoft.Bcl.HashCode | MIT | Copyright (c) .NET Foundation and Contributors |

### 1.4 平台组件（不是本产品的一部分，随 Windows 提供）

| 组件 | 说明 |
| --- | --- |
| .NET Framework 4.8 | 微软可再分发组件，按 Microsoft 的可再分发条款随应用分发；目标机通常已随 Windows 10/11 内置 |
| Windows Forms | 属 .NET Framework 的一部分；本程序**没有**使用任何商业第三方 UI 控件（DevExpress / Infragistics / Telerik 等） |

---

## 2. 各许可证对本产品的实际要求

| 许可证 | 要求 | 本产品的履行方式 |
| --- | --- | --- |
| MIT | 再分发时保留版权声明与许可文本 | 本文件第 4 节（MIT 全文 + 版权说明） |
| BSD-3-Clause | 再分发二进制时再现版权声明、条件列表与免责声明；不得用作者名背书 | 本文件第 5 节（PDFium 全文）；`THIRD-PARTY-LICENSES.txt` 亦含同样段落 |
| Apache-2.0 | 附许可证副本、保留版权 / NOTICE、声明修改（若有） | 全文见 `THIRD-PARTY-LICENSES.txt`；本产品**未修改**这些库的源码 |
| Public Domain（SQLite） | 无强制义务 | 在此声明来源即可 |
| LGPL-2.1（FFmpeg） | 动态链接可用闭源，但须附 LGPL 全文并允许替换该库 | **默认发布已剔除**，见第 6 节 |

> 以上全部是**宽松型**许可：允许商用、允许闭源再分发，**不要求公开本产品源码**。
> 本产品不含任何 GPL / AGPL 组件，因此不存在「必须开源」的义务。

---

## 3. Apache-2.0 许可证全文在哪里

Apache-2.0 全文（约 11 KB）在发布包根目录的 **`THIRD-PARTY-LICENSES.txt`** 里
（来自 `CadPartSplitter\LICENSE`，与 OpenCV 官方分发包附带的许可合集一致），
也可从 https://www.apache.org/licenses/LICENSE-2.0 获取。

只想知道「包含了什么」，看本文件即可；**对外分发时两个文件都要保留**。

## 4. MIT License（适用于第 1.1〜1.3 节标注为 MIT 的组件）

```
MIT License

Copyright (c) the respective authors of each component listed in section 1:
  ExcelDataReader                              https://github.com/ExcelDataReader/ExcelDataReader
  Docnet.Core                                  https://github.com/GowenGit/docnet
  System.Buffers / System.Memory /
  System.Numerics.Vectors / System.ValueTuple /
  System.Runtime.CompilerServices.Unsafe /
  Microsoft.Bcl.HashCode                       Copyright (c) .NET Foundation and Contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

> 各组件原始的版权行以其 NuGet 包内的 LICENSE 文件为准（上表已给出上游仓库地址）。
> 需要逐组件精确版权行时，从 NuGet 缓存
> `%USERPROFILE%\.nuget\packages\<包名>\<版本>\` 里取。

## 5. BSD 3-Clause License（PDFium）

```
Copyright 2014 The PDFium Authors

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * Neither the name of Google Inc. nor the names of its
contributors may be used to endorse or promote products derived from
this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

PDFium 内部还打包了 libpng / LibTIFF / FreeType / lcms / OpenJPEG / zlib / libjpeg-turbo / ICU 等
子组件，它们的许可全文同样在 `THIRD-PARTY-LICENSES.txt` 里。

## 6. 已剔除的组件：FFmpeg（LGPL-2.1）

`OpenCvSharp4.runtime.win` 会带两个 **LGPL-2.1** 的 FFmpeg 预编译包装：

```
opencv_videoio_ffmpeg4100_64.dll   （约 26 MB，x64）
opencv_videoio_ffmpeg4100.dll      （约 23 MB，x86）
```

本产品只做 PDF / 位图处理，**从不使用 OpenCV 的视频 IO**
（源码里没有 `VideoCapture` / `VideoWriter` / `Cv2.Video*` 调用），
所以 `Tools\Publish-Signed.ps1` 默认在打包时把它们删掉（参数 `-DropUnusedNative`，默认开启）。

这样做同时解决三件事：

1. **LGPL 合规面消失**——不必再随包附 LGPL 全文、也不必声明「该动态库可被替换」；
2. 发布包体积减少约 50 MB；
3. 缩小安全软件的静态特征面（这两个文件是挖矿木马 / 下载器的常见打包对象，
   见 `docs\病毒误报_对策.md` 第 1 章第 4 项）。

如果将来真的要用视频功能，请改成 `-DropUnusedNative:$false`，并在
`THIRD-PARTY-LICENSES.txt` 里补上 LGPL-2.1 全文
（https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html）
以及「用户可以用自己编译的同名 dll 替换它」的说明。

---

## 7. 维护方式

* 新增 / 升级 NuGet 包时，**同步更新第 1 节的表格**（组件、版本、许可证、来源）；
* 若新包使用 GPL / AGPL / SSPL / Polyform / Commons Clause 之类**带传染性或商用限制**的许可，
  先停下评估——这类许可会让整个产品必须开源或付费，不能直接合入
  （曾经踩过的类型：EPPlus 5+、iTextSharp、Ghostscript、Spire/Aspose 商业库）；
* 发布脚本会检查本文件与 `THIRD-PARTY-LICENSES.txt` 是否存在，缺失则**打包失败**，
  所以不要删掉这两个文件；
* 本文件说的是**开源许可证**层面的义务。数据保密（图纸外发）、凭据管理、
  公司名义使用等问题另见 `docs\许可与合规_检查清单.md`。




