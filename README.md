# ClipboardPanel

Windows 桌面剪贴板小组件。用 `Ctrl+V` 浏览文本、链接和图片，选择历史记录，或先编辑再粘贴。也可以切到桌面常驻模式，保留原生粘贴行为。

<img src="docs/dark.png" alt="深色模式下的剪贴历史" width="365"> <img src="docs/light.png" alt="浅色模式下的图片预览" width="365">

## 下载与运行

**[下载 Windows x64 免编译版](https://github.com/Kibninet/ClipboardPanel/releases/latest/download/ClipboardPanel-win-x64.zip)** · [所有版本](https://github.com/Kibninet/ClipboardPanel/releases)

将 ZIP 完整解压到固定目录，双击 `ClipboardPanel.exe`。压缩包已包含 .NET 运行时，请保留同目录的 DLL 和 `ui` 文件夹。若电脑缺少 WebView2，请安装 [Microsoft Edge WebView2 运行时](https://developer.microsoft.com/microsoft-edge/webview2/)。

首次启动会登记当前用户的登录自启动。可以在系统托盘菜单里关闭自启动、暂停监听、清理未收藏的历史或退出应用。升级时先从托盘退出旧版，再把新版解压到原目录。

## 从源码构建

在 Windows x64 上安装 .NET 8 SDK 和 Microsoft Edge WebView2 运行时。在项目根目录的 PowerShell 中运行以下命令。

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o release
.\release\ClipboardPanel.exe
```

## 操作

- 点右上角图钉，按一般、置顶、常驻的顺序循环切换。一般模式失去焦点会隐藏，置顶模式会保留完整面板。两种模式下按 `Ctrl+C` 正常复制，按 `Ctrl+V` 唤出面板，按回车或点右下角按钮贴回原窗口。
- 常驻模式保留一条置顶的圆头搜索栏。轻点展开，点击外部或按 `Esc` 收起，收起后搜索栏仍在其他普通窗口上方。系统正常处理复制和粘贴，组件在后台记录剪贴板变化。外部 `Ctrl+V` 按键计入使用统计，无法确认目标应用是否接受了粘贴。选择历史后按回车或点复制图标，将该条目放回系统剪贴板。
- 底部旋钮从左到右分别是白天、跟随系统、黑夜。拖动时实时预览明暗，松开后保存所选模式，也可以点击或滚动切换。拖动放大镜或面板上沿移动窗口，收起时整条都能拖动。拖动右边、底边或右下角调整大小。设置保存在 `%LOCALAPPDATA%\ClipboardPanel\panel.json`，托盘菜单可重置大小和位置。
- 浅色模式下，左侧圆点由深到浅分别代表文本、图片和链接。深色模式下灰阶反转。点击日期后沿日期条滑动即可预览往日记录。日期条默认向上展开，靠近屏幕顶端时向下展开。悬停在书签按钮上可以查看时间和使用统计。在搜索框里用上下键选择结果，按回车确认。
- 在面板内，`Ctrl+C` 和 `Ctrl+V` 沿用常规复制与粘贴。点选条目后，可以按铅笔编辑，或用编辑框下方的插入按钮把另一条历史插入光标处。
- 沿左侧轨道移动可以切换条目。记录较多时可用滚轮或 `Page Up`、`Page Down` 翻页。日期镜片展开后可用滚轮查看更多日期。搜索框可以搜索全部历史日期。
- 近 7 天内粘贴至少 3 次、且跨至少 2 天的条目会自动加入书签。书签也可手动添加或移除。历史最多 500 条或 128 MiB，优先清理最早的未收藏内容。记录保存在 `%LOCALAPPDATA%\ClipboardPanel`。
- 编辑框支持翻译选中文字，未选中时使用整份草稿。若系统环境中配置了 `CLIPBOARD_TRANSLATOR_KEY`，面板会调用 Microsoft Translator 并允许采用返回的译文。区域资源还需配置 `CLIPBOARD_TRANSLATOR_REGION`。没有配置时，点击翻译后出现浏览器入口，点此入口会把选中文字交给网页翻译。
- 高权限或禁止模拟输入的应用可能无法接收自动粘贴。遇到这种情况，可按提示在目标窗口使用右键粘贴。

## 存储和自检

剪贴历史及图片保存在本机，未做应用层加密。处理敏感内容时可从托盘菜单暂停监听。点击网页搜索或网页翻译会将所选文本交给外部服务。

下列界面自检使用临时目录和示例记录，不安装全局快捷键。检查结果写入 `release\verify-result.txt`。

```powershell
Start-Process .\release\ClipboardPanel.exe -ArgumentList '--verify-ui' -Wait
Get-Content .\release\verify-result.txt -Encoding UTF8
```

## 字体与第三方资源

仓库不含苹方字体二进制文件。未安装苹方时会回退到系统中文字体。可将有权使用的字体放在 `ui/fonts` 下，文件名为 `PingFangSC-Regular.woff2` 和 `PingFangSC-Medium.woff2`。图标使用 Lucide，见 `ui/LUCIDE-LICENSE`。

控件的折射算法改编自 [Glisse](https://github.com/0kzh/glisse)，许可证见 `ui\GLISSE-LICENSE`。面板使用系统明暗配色和原生圆角裁切，未开启 Windows 矩形背景材质。图片预览会隐藏识别到的窄黑边，粘贴保留原图。

界面进程异常时会自动尝试重建。诊断日志位于 `%LOCALAPPDATA%\ClipboardPanel\diagnostics.log`，记录异常类型、错误码和调用栈。
