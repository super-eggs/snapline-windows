## 中文更新

- 截图时按逗号或句号回放历史，按 Esc 回到本次选区。框选前后都能直接点击「上一张」「下一张」。
- 按 Ctrl+M 显示或隐藏截图瞬间的鼠标指针。选区覆盖指针时，复制、保存和贴图都会保留你的选择。
- 控件边框先高亮，父级在后台继续识别。用滚轮切换层级，按 Tab 切换整窗和控件，按 R 复用上次选区。
- 截图工具栏新增半透明荧光笔，形状和线条按组展开。快捷键面板会避开工具栏，全屏时保留两行常用操作。
- 减少历史缩略图占用的内存，加快选区微调和截图文件夹收集。纯截图版和文字识别版均包含以上改进。

## English updates

- Press comma or period to browse previous captures. Esc restores your current selection. The history buttons work before and after you select an area.
- Press Ctrl+M to show or hide the pointer captured at the start. Your choice carries over when you copy, save or pin a region that includes the pointer.
- Snapline highlights the control under the pointer while it finds parent elements in the background. Scroll to change levels, press Tab to switch between windows and controls, or press R to reuse the last region.
- Highlight text with a translucent marker and expand grouped shape and line tools. In full-screen captures, the shortcut panel keeps just the history and pointer controls.
- History thumbnails use less memory. Fine adjustments and screenshot folder collection are faster. Both editions include these changes.

## 下载与安装

- **纯截图版**适合截图、标注和贴图。双击 `Snapline-Setup-1.2.0-x64.exe` 安装，或解压 `Snapline-Portable-1.2.0-x64.zip` 后运行 `Snapline.exe`。
- **文字识别版**含纯截图版的功能和内置离线提字组件。双击 `Snapline-OCR-Setup-1.2.0-x64.exe` 安装，或解压 `Snapline-OCR-Portable-1.2.0-x64.zip` 后运行 `Snapline.exe`。
- **SHA256SUMS.txt** 提供下载文件的 SHA-256 校验值。

升级前请先保存要保留的临时贴图，并从托盘退出旧版。安装到当前用户目录，无需管理员权限。卸载保留 `%LOCALAPPDATA%\Snapline` 中的截图和配置。

需要 .NET Framework 4.8 或更高版本。安装包会检查运行时，不会自动下载安装。安装包及程序暂未进行代码签名，Windows 可能显示未知发布者或 SmartScreen 提示。

## Downloads

- **Screenshot edition** includes capture, annotation, and pinning. Run `Snapline-Setup-1.2.0-x64.exe` to install or extract `Snapline-Portable-1.2.0-x64.zip` and run `Snapline.exe`.
- **OCR edition** adds built-in offline text extraction. Run `Snapline-OCR-Setup-1.2.0-x64.exe` to install or extract `Snapline-OCR-Portable-1.2.0-x64.zip` and run `Snapline.exe`.

Save any pins you want to keep, then quit the old version from the system tray. Requires Windows 10 or 11 x64 and .NET Framework 4.8 or later. The binaries are unsigned. Use `SHA256SUMS.txt` to verify your download.
