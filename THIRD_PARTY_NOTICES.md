# PlotNib 许可与第三方组件

PlotNib 自有源码和配套文档按 [Apache-2.0](LICENSE) 分发。下列组件保留各自许可。打包文件中保留版权说明、许可证和版本信息，便于审核与再分发。

## 默认源码包、插件包和便携包

- **图标。** 网页包含 [Lucide](https://lucide.dev/license) 1.8.0 的图标数据。Lucide 使用 ISC 许可，其中源于 Feather 的图标保留 MIT 许可。[原始声明](web/vendor/LUCIDE-LICENSE.txt) 包含两份许可及相关图标清单。
- **教学材料。** 办公楼任务、演示图元和意见用于演练设计与会审。源码中的 `web/concept-comparison.png` 是使用 OpenAI 生图工具制作的两版建筑效果示意，同一图片也内嵌于方案页和插件资源。该图用于对照方案，不代表 CAD 精确渲染、已建工程或专业审查结论。
- **可选 DWG 解码器。** 默认构建使用 CAD 导出的快照，未分发 [@mlightcad/libredwg-web 0.9.15](https://github.com/mlightcad/libredwg-web) 的 JS、WASM 和 npm 包。保留了 [GPL-3.0 许可文本](web/vendor/COPYING.GPLv3) 供可选构建参考。自行分发含该组件的构建时，应单独核对适用许可、修改说明和对应源码提供要求。

## 仅 Windows x64 便携包

便携包内的 `runtime/` 来自 [CPython 3.14.11 官方 Windows x64 嵌入式发行包](https://www.python.org/downloads/release/python-31411/)。发布程序核对上游 ZIP 的 SHA-256 后，保留全部文件内容和内附许可，不替换其 DLL。发行包的 SHA-256 为 `52b9775fe08eb7344068fb2ea161482cd78fdccbbe921603271cd60aaaec5964`。

- **CPython。** Python Software Foundation License Version 2。见随附的 `runtime/LICENSE.txt`，其中含 Python 的历史许可和所列依赖的声明。另见 [Python 许可说明](https://docs.python.org/3.14/license.html)。
- **OpenSSL 3.5.10。** `runtime/libcrypto-3.dll` 和 `runtime/libssl-3.dll` 的文件版本版权声明为 Copyright 1998-2026 The OpenSSL Authors. All rights reserved. 上游使用 [Apache License 2.0](https://github.com/openssl/openssl/blob/openssl-3.5.10/LICENSE.txt)，同版许可证全文见发行包根目录 [LICENSE](LICENSE)。参阅 [OpenSSL 许可说明](https://openssl-library.org/source/license/)。
- **其他运行库。** SQLite、libffi、压缩模块和 Microsoft Visual C++ 运行库等随上游嵌入式包提供。保留上游各组件的权利声明和适用条款。将这些库拆出另行分发前，请按各自来源重新核查。

## 可选 PDF 读取组件

采用 `--with-pdf` 构建的便携包包含 [pypdf 6.21.4](https://pypi.org/project/pypdf/6.21.4/)，用于本机核对页数、图幅、图号和图签。随包保留 BSD-3-Clause 许可全文和版权信息，见 `runtime/pypdf-LICENSE.txt`。

## 外部软件与项目资料

AutoCAD、天正、第三方 AI 客户端、私有图库和规范原文由使用者自行取得并按各自授权使用。发布包不附带商业 CAD 主程序、厂商 SDK 或个人项目。第三方名称用于说明兼容性，不表示与其存在隶属或背书关系。
