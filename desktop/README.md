# 清读桌面版

「清读」的 Windows 独立窗口版本。它把网页版的阅读界面装进 WebView2，并常驻成一个安静的小悬浮球。

## 交付文件与首次运行

- 单文件程序：`清读.exe`（项目根目录，约 0.78 MB）。
- 把 exe 放到任意普通本地文件夹并运行一次，清读会在当前用户名下登记 `.md` / `.markdown` 的打开方式。
- 安装或第一次运行时只写入当前用户（`HKCU`），不需要管理员权限；没有修改系统级文件关联。
- 已在 Windows 10 22H2 x64 上完成双击文件、第二实例、悬浮球、小窗、滚轮、关闭和退出的桌面测试。

## 它会做什么

1. **静默驻留**：启动后只在桌面右下角出现一颗 58 px 的书籍悬浮球。悬浮球不抢当前应用的焦点，也不会出现在任务栏或 Alt+Tab 中；它会待在系统托盘里。
2. **悬浮球操作**：左键单击打开完整阅读窗口；按住拖动可以换位置（位置自动记住）；右键（或托盘图标右键）有打开阅读器、打开文件、设为默认、开机启动和退出。
3. **资源管理器里自动预览**：当资源管理器处于前台，并且键盘焦点在一个 Markdown 文件项目上时，悬浮球会平滑移动到该文件项目旁，再展开一个 400 × 360 的无边框圆角小窗。
4. **滚轮阅读**：鼠标在小窗上时，滚轮 / 触控板会滚动 Markdown。滚动由宿主拦截 `WM_MOUSEWHEEL` 后交给页面完成，所以即使 Windows 关闭了“悬停时滚动非活动窗口”，也仍然可用。
5. **移开就收起**：指针进入过小窗后再移出约 0.3 秒，小窗收起回悬浮球。同一个仍保持焦点的文件不会立刻再次弹出；把焦点切走再回来，或切到另一个 Markdown 文件，会再次展开。
6. **焦点离开也收起**：焦点移到地址栏、搜索框或非 Markdown 项目，或者切到其他应用后，小窗会自动收起为悬浮球。
7. **展开完整阅读窗口**：双击 `.md` 文件（由文件关联启动），或点击小窗标题条上的“展开”，都会打开完整的清读窗口，内容和网页版一致，有目录、主题切换、代码复制与阅读进度。
8. **单实例**：再次双击文件只会把路径转交给已运行的进程并打开完整窗口，不会再开一个托盘图标或悬浮球。
9. **关闭不是退出**：点主窗口的关闭按钮会把主窗口藏起来，悬浮球回到右下角；程序仍在后台。要真正结束，请右键悬浮球或托盘图标选“退出清读”。

## 文件关联

启动时会检查 HKCU 下 `.md` / `.markdown` 的默认值：

- 若默认值为空或已经是清读，就设为 `Qingdu.Markdown`；
- 若 Windows 已经为这个扩展名保存了其他应用的用户选择（`UserChoice`），不会强行覆盖，而是在“打开方式”里登记清读；
- 右键悬浮球或托盘图标选“设为默认 Markdown 打开方式…”会再次尝试，并在 Windows 拒绝时打开系统“默认应用”设置页，让你手动选中清读。

已登记的文件类型还有 `.mdown`、`.mkd`、`.mkdn`、`.mdwn`（只在“打开方式”里，不抢占它们的默认值）。

## 开机自动启动

悬浮球或托盘右键菜单中的“开机自动启动”：

- 开启时写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `Qingdu` 值，内容是带引号的当前 exe 路径；不需要管理员权限。
- 写入后会立即读回校验，并在托盘中提示“已开启开机自动启动”；菜单勾选状态同步更新。再点一次会删除该值并提示已关闭。
- 如果 exe 被移动到另一个文件夹，只要启动项仍指向它，清读下一次启动会自动把 `Qingdu` 值更新到新路径。
- 写入失败时会给出原因。最常见的原因是程序被以低完整性（受限目录）直接运行：Windows 会拒绝写启动项，也会限制资源管理器焦点读取。此时窗口会提示“运行位置受限”，请把 exe 移到普通本地文件夹后再运行，或直接双击 `.md` 用已安装的版本打开。
- 也支持把快捷方式放入 `shell:startup`（启动文件夹）作为手动替代方案。启动项可在任务管理器的“启动”页确认或禁用。

版本 1.1.1 起，开机自启写入会做读回校验、结果提示和低完整性专项错误说明；网页版不受影响。

## 运行环境

- Windows 10 / 11 x64（已在 Windows 10 22H2 x64 上测试；Windows 11 未实机验证）。
- .NET Framework 4.8（Windows 10 22H2 / Windows 11 自带）。
- Microsoft Edge WebView2 Runtime。Windows 10/11 随 Edge 通常已经安装；没有的话可从 Microsoft 官网安装 Evergreen Runtime。
- 发布包未做代码签名；从网络下载后首次运行可能被 Windows SmartScreen 提示，请核对来源或自行构建。

`清读.exe` 已内嵌：

- 阅读页面（就是仓库根目录的网页版，单文件资源）；
- WebView2 托管程序集与 `WebView2Loader.dll`（x64，通过 Costura.Fody 打成单文件）；
- 应用图标。

因此分发时只需要这一个 exe，无需旁的 DLL，也无需另外安装 .NET 运行时。浏览器运行时本身（WebView2）仍使用系统已安装的版本。

## 源码与构建

目录：

```text
desktop/
  Qingdu.Desktop.csproj     .NET Framework 4.8 WinForms 项目
  Program.cs                入口、单实例与 IPC
  AppController.cs          悬浮球 / 预览小窗 / 主窗口 / 托盘的状态机
  ExplorerFocusMonitor.cs   通过 Win32 焦点 + UI Automation + Shell 读取资源管理器中聚焦的 Markdown 文件
  FloatingBallForm.cs       自绘悬浮球与拖动
  PreviewForm.cs            无边框预览窗、滚轮消息过滤
  MainForm.cs               完整阅读窗口
  ReaderWebSurface.cs       WebView2 宿主与网页消息桥
  FileAssociationService.cs HKCU 文件关联
  AppInfrastructure.cs      路径、日志、设置、编码读取
  NativeMethods.cs          Win32 导入
  costura_win_x64/          内嵌的 x64 WebView2Loader.dll
  FodyWeavers.xml           Costura 配置
  assets/                   应用图标
  preview/                  验证截图、断言清单与可复现预览素材
  tests/QingduTestTools.ps1 桌面冒烟测试辅助函数
  tests/desktop-smoke.ps1   17 项桌面行为自动断言
```

构建需要 .NET SDK（已在 9.0.316 上构建成功；项目目标为 `net48`）：

```powershell
cd desktop
dotnet build Qingdu.Desktop.csproj -c Release
```

输出 `desktop/bin/Release/net48/Qingdu.exe` 即是单文件成品。内部的 `md-viewer.html` 会在编译时嵌入，因此修改网页版界面后重新构建桌面版即可同步。

调试时可以启动：

```powershell
.\Qingdu.exe --debug-log --no-association
```

调试日志写入 `%LOCALAPPDATA%\Qingdu\debug.log`，其中的路径、焦点与滚动记录只在本机；正常启动不写调试日志。

## 状态与数据

- 悬浮球位置：`%LOCALAPPDATA%\Qingdu\settings.txt`
- 主题偏好：WebView2 用户数据目录 `%LOCALAPPDATA%\Qingdu\WebView2` 内的页面 `localStorage`
- 调试日志：仅在带 `--debug-log` 启动时写入 `%LOCALAPPDATA%\Qingdu\debug.log`
- 文档正文与路径不会被本程序保存；预览 / 主窗口读取的文件不落盘到应用数据目录
- 开机启动：默认关闭。在悬浮球或托盘菜单里勾选后写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `Qingdu` 值（详见上面的“开机自动启动”一节）
- 退出：悬浮球 / 托盘右键菜单“退出清读”，或执行 `Qingdu.exe --exit` 通知正在运行的实例退出

## 已验证的桌面行为

在 Windows 10 22H2 x64 的真实桌面会话中验证了：

- 启动后只出现悬浮球；使用 `WS_EX_NOACTIVATE` 后前台焦点没有被悬浮球抢走。
- 通过真实的悬浮球右键菜单验证“开机自动启动”的开启 → 关闭 → 再次开启：`HKCU\Software\Microsoft\Windows\CurrentVersion\Run\Qingdu` 随勾选状态写入、删除并恢复，值为带引号的已安装 exe 路径；读取保存在 Run 里的命令可以正常启动静默悬浮球。菜单勾选状态见 `preview/autostart-menu.png`。
- 在资源管理器中把键盘焦点设到 `README.md`：悬浮球滑向文件（约 190 ms 动画），随后在文件项旁打开 400 × 360 的预览窗。
- 向预览窗发送 `WM_MOUSEWHEEL` 滚轮消息后，页面 `scrollY` 从 0 增加到 417；随后在同一窗口继续发送滚轮消息，滚动位置继续增长。
- 将鼠标移入再移出预览窗，约 0.3 秒后收起，悬浮球回到保存的位置；同一文件保持焦点时没有立刻反复弹出。
- 用 UI Automation 调用小窗“展开”按钮，完整窗口打开并被带到前台。
- 主窗口打开后使用第二实例传入 `README.md` 路径：进程仍只有 1 个，主窗口标题为 `README.md · 清读`。
- 用 `Start-Process README.md` 走 Shell 文件关联（等价于资源管理器双击文件）：启动已安装的清读并打开完整窗口，且带到前台。
- 向主窗口发送关闭命令（等价于点右上角 X）：主窗口隐藏，进程仍存活，悬浮球重新出现；点击悬浮球可重新打开已有的主窗口。
- 退出后再次通过 `.md` 关联冷启动：完整窗口直接出现，不需要先有悬浮球。
- 将 `Qingdu.exe` 单独复制到一个新目录（不带配置文件和 DLL）后，预览窗仍能初始化，确认单文件是自包含的。
- 从一个带低完整性标签的副本启动时，会提示“运行位置受限”；点击“开机自动启动”时显示针对性的原因说明，且不会覆盖已有的（指向正常安装版的）启动项。

验证截图与断言清单在 `desktop/preview/`。打开一个包含 Markdown 文件的资源管理器窗口后，可在 Windows PowerShell 中运行 `desktop\tests\desktop-smoke.ps1` 重新执行这组 17 项断言。

## 已知边界

- 触发预览的是 Windows 文件资源管理器的文件列表焦点（`CabinetWClass` / `ExploreWClass`）。桌面图标、文件选择对话框、第三方文件管理器不会触发小窗；它们仍可通过清读的完整窗口阅读。
- 这是 Windows 10 上的实现与实测；Windows 11 的文件资源管理器焦点结构不完全相同，未能在本轮环境中实机验证。
- 预览小窗固定为 400 × 360 左右；它会在文件项的右侧优先展开，空间不足时放到左侧或屏幕边缘内。
- 主题设置沿用网页版的 `localStorage`；主窗口关闭再打开会保留当前页面内容，但程序退出重启后需要重新打开文档（不保存上次文档）。
- 完整的 Markdown 边界（原始 HTML 不执行、远程图片可加载、相对路径本地图片不会跟随等）与网页版相同，见根目录的 `README.md`。
