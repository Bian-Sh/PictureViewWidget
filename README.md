# 看图挂件（PictureViewWidget）

简体中文 · [English](README.en.md)

**把本地图片文件夹变成 Windows 桌面上的无边框相框。** 可以同时打开多个挂件，各自轮播和记住取景。照片从原位置读取，不用导入，也不会被覆盖。

[获取与运行](#获取与运行) · [操作速查](#操作速查) · [相册管理](#相册管理) · [从源码开发](#从源码开发)

![看图挂件显示风景照片，画布底部有翻页、计数、旋转和文件操作图标，上方展开了照片信息](docs/images/widget-toolbar.png)

*底部工具栏把翻页、旋转和文件操作集中在图内，图外白横杆仍用于移动挂件。截图中的摄影作品来自 [Andrew Ridley](https://unsplash.com/photos/Kt5hRENuotI)（Unsplash）。*

## 获取与运行

从 [GitHub Releases](https://github.com/Bian-Sh/PictureViewWidget/releases/latest) 下载 `PictureViewWidget-Setup-X.Y.Z-win-x64.msi`。安装包自带 .NET 和图片解码库，安装后是多文件，无需另装运行时。

1. 双击 MSI 安装，按 Windows 提示授权。安装后可从桌面快捷方式或开始菜单打开 `PictureViewWidget`；首次启动时会看到内置色卡和相机提示。
2. 在图面上右键，选择 **「选择图片文件夹」**。选中文件夹后即可浏览。
3. 按 `Ctrl+,` 打开 **「相册设置」**，调整子文件夹扫描、轮播间隔与排除项；按 `Ctrl+N` 可新建另一个挂件。

**升级**：建议先从托盘选择「退出应用」，再安装更高版本的 MSI；仅关闭挂件不会退出应用。若安装成功但未提示关闭正在运行的实例，从托盘退出后再用桌面快捷方式或开始菜单启动，并在「关于」确认版本。再次运行同一个 MSI 可能进入维护模式，不等于重新安装或升级。升级不会覆盖相册配置。

**卸载**：若已开启「随 Windows 登录启动」，先在托盘关闭它；退出应用后，在 Windows「已安装的应用」中卸载。首版 MSI 未做代码签名。

### 安装时报错 `2932`

以下是旧安装包的已知故障。新版使用直接启动程序的普通快捷方式，不再写入旧版的 `WidgetIcon.exe` 图标缓存。

- **现象**：运行 MSI 后弹出 `The error code is 2932`，安装未完成。
- **原因**：已确认在一台启用 360 安全卫士的电脑上，其「修改系统文件」防护阻止了 `msiexec.exe` 在 `C:\Windows\Installer` 中写入快捷方式图标缓存 `WidgetIcon.exe`。其他环境出现 `2932` 时，请先核对防护日志，不能仅凭错误码判定为杀毒软件拦截。
- **处理**：确认安装包来自 GitHub Releases，并用 `Get-FileHash -Algorithm SHA256 <MSI 路径>` 与发布页的 `SHA256SUMS.txt` 核对。若防护日志与上述记录一致，且安全软件支持单次允许，仅允许本次安装后重试；若不能单次允许，可按下文[从源码构建免安装版](#从源码开发)，或联系管理员处理。不建议关闭防护或将整个系统目录加入白名单。

## 操作速查

键盘快捷键在挂件获得焦点时生效。鼠标进入有照片的画布时，图内底部会出现图标工具栏；窄窗口把部分操作放进「更多」。有多张可浏览照片且启用轮播时，悬停会暂停，移开后重新计时。

| 想做什么 | 怎么操作 |
| --- | --- |
| 切换上、下一张 | 点击底部箭头，或按 `←` / `→`；中间显示 `当前位置 / 总数`，到两端时循环 |
| 旋转照片 | 底部左旋或右旋一次转 90°；切回仍记得角度，关闭挂件后还原，不改原文件 |
| 查看或定位照片 | 点击信息图标查看文件名、原始像素尺寸和文件大小；点击文件夹图标在资源管理器中选中原图 |
| 将照片移入回收站 | 点击回收站图标并核对文件名后确认；只移入 Windows 回收站，不永久删除 |
| 刷新新增照片 | 右键选择「重新扫描」；保留仍可用的当前照片及取景，更新计数并把新增照片加入翻页和轮播 |
| 跳过当前图片 | 右键选择「排除当前图片」；原文件不变，可在「相册设置」中取消排除 |
| 缩放与平移 | 滚轮以光标为中心缩放；放大后按住鼠标左键拖动图片 |
| 框选放大 | `Alt` + 左键拖出范围；拖动时按 `Esc` 取消 |
| 用小地图定位 | 缩放后小地图出现在右下方时，悬停预览、点击确认，或按住左键实时拖动 |
| 恢复默认取景 | 按 `Home`，或右键选择「重置取景」 |
| 移动或缩放挂件窗口 | 左键拖底部横杆，或用中键拖动挂件；拖右下角点阵可调整窗口大小 |
| 新建挂件 / 相册设置 | `Ctrl+N` / `Ctrl+,`，也可从右键菜单进入 |
| 关闭当前挂件 | `Ctrl+W`、底部横杆右侧圆点，或右键「关闭此挂件」；不会删除相册 |
| 移除当前挂件 | 右键「移除此挂件」；移除该挂件及其保存的配置和取景，不删除原图 |

**置顶**：右键选择「始终置顶 → 启用置顶」。选项按挂件保存，默认关闭。置顶后默认让出同一屏幕的全屏应用，退出全屏时恢复；也可勾选「全屏应用上仍置顶」。独占全屏仍可能受 Windows 限制。

**窗口尺寸**：右键选择「窗口尺寸」。图片驱动模式高度跟随图片，旋转后也会调整；正方形、横屏、竖屏和自定义模式在换图或旋转时维持尺寸，照片等比铺满画布。选择「自定义…」，可单击输入宽高，也可在输入框上按住左键左右拖动，挂件会立即预览。保存才切换到自定义，取消恢复原样。保存后也可以拖右下角继续调整。每种模式保留自己的窗口尺寸和照片取景。

**圆角**：右键选择「外观 → 直角／小圆角／大圆角」，或打开「自定义圆角」拖动滑条实时预览。选「保存」后记住此挂件的设置，取消恢复原样。默认是直角。

**语言**：右键「界面语言」可切换简体中文、English、日本語和繁體中文。

**系统托盘**：挂件不占用任务栏按钮。双击 Windows 通知区域里的看图挂件图标可打开挂件；右键可以新建、打开已保存的相册或退出。「相册设置」子菜单可指定已打开的挂件。关闭最后一个挂件后，仍可从托盘打开。图标未显示时，可在通知区域的隐藏图标菜单中找到它。

**关于**：在挂件图面或托盘图标上右键选择「关于…」，可查看正在运行的版本和作者 `Bian-Sh`，并点击链接打开 [GitHub 源码仓库](https://github.com/Bian-Sh/PictureViewWidget)。

![关于窗口显示已运行的版本、作者 Bian-Sh 和可点击的 GitHub 源码链接](docs/images/about-dialog.png)

## 相册管理

![相册设置显示小狗、小猫和兔子的缩略图、裁剪倍率、排除状态与轮播设置](docs/images/album-settings.png)

*相册设置：兔子照片被排除，文件仍保留在原位置。*

- **轮播和刷新**：每个相册都可单独设置「包含子文件夹」、自动轮播与间隔（默认 5 秒，可设为 1–3600 秒）。应用不自动监听目录；新增照片后在挂件上右键选择「重新扫描」，空相册也可以用同一命令载入第一张照片。
- **预览和取景**：悬停缩略图查看较大的预览和文件名；文件名与排除列可排序。裁剪列显示实际缩放、已保存的相对倍率（如已放大），悬停可核对原图像素范围。每张照片的取景单独保存。
- **批量排除**：在表格左侧拖选，或用 `Shift` 连选、`Ctrl` 跳选；也可用「全选」「反选」。按 `空格` 切换选中行的排除勾选，点击「保存」后才生效，不删除图片。
- **定位与删除**：只选一项时可在资源管理器中定位文件。删除须确认，只移入 Windows 回收站；无法确认回收时不会改为永久删除。删除立即生效，取消相册设置不会撤销。
- **重新打开**：右键「打开已保存的相册」即可打开或切换到已有挂件。应用启动时会读取配置，只恢复上次退出时仍打开的已设置相册；没有要恢复的相册时只驻留托盘。未选择文件夹的挂件不会保存。

## 图片格式与本地数据

| 范围 | 说明 |
| --- | --- |
| 已验证格式 | JPEG、PNG、BMP、GIF、TIFF、ICO、WebP、AVIF、QOI |
| 按文件尝试解码 | HEIF / HEIC、PSD、JPEG XL 和部分相机 RAW 等；能否打开取决于文件编码和随包解码器 |
| 显示限制 | 动图、多页图像只显示首帧或首页。超大图像可能等比例降采样，也可能因解码限制而无法打开；无法读取的图片会跳过，并在预览表中标明 |

- 相册路径、排除项、窗口尺寸和照片取景等保存在 `%LOCALAPPDATA%\PictureViewWidget\albums.db`（SQLite）。升级时自动导入旧配置，保留 `albums.json` 和已有备份；旧宽度和照片取景归入图片驱动模式。备份配置不会复制源照片，迁移或移动文件夹后请重新选择位置。
- 「随 Windows 登录启动」是应用级开关，默认关闭；仅可在系统托盘图标的右键菜单中切换，不在「相册设置」中。开启前请将程序放在固定位置。

## 从源码开发

应用使用 **C# / WPF**、**.NET 10** 与 **Magick.NET**，测试使用 **xUnit**。在 Windows 上安装 [.NET 10 SDK](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)，进入仓库根目录后执行：

```powershell
dotnet run --project src/PictureViewWidget
dotnet test PictureViewWidget.slnx
```

离线体验时可传 `--data-dir`，使用独立相册配置，不读取默认相册，也不修改 Windows 登录启动项：

```powershell
dotnet run --project src/PictureViewWidget -- --data-dir .\outputs\local-profile
```

本地构建 Windows x64 自包含版本（文件夹产物，不是安装包）：

```powershell
$stamp = Get-Date -Format 'yyyy-MM-dd_HHmmss'
dotnet publish src/PictureViewWidget -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o ".\outputs\${stamp}-win-x64"
```

保留输出目录内的全部文件，从该目录运行 `PictureViewWidget.exe`。应用源码位于 [`src/PictureViewWidget`](src/PictureViewWidget)，测试位于 [`tests/PictureViewWidget.Tests`](tests/PictureViewWidget.Tests)；交互和状态规则见[设计说明](docs/design.md)。

## 打包与发布

在 Windows 上用 PowerShell 7 从仓库根目录运行。WiX 版本由项目的工具清单固定：

```powershell
dotnet tool restore
$tag = 'v0.1.0'
$stamp = Get-Date -Format 'yyyy-MM-dd_HHmmss'
$output = "outputs/${stamp}-${tag}"
./installer/release-package.ps1 -Tag $tag -Directory $output
./installer/release-package.ps1 -Tag $tag -Directory $output -VerifyOnly
```

`-VerifyOnly` 也适用于已下载、带普通快捷方式的安装包；将 MSI 和 `SHA256SUMS.txt` 放在同一目录即可。较旧的安装包使用对应版本的验证脚本。脚本按 Tag 读回 MSI 版本，核对平台、关键文件、桌面与开始菜单快捷方式和 SHA-256。未发布过的 `vX.Y.Z` 稳定 Tag 推送到 GitHub 后，[发布工作流](.github/workflows/release.yml)会检出 Tag 指定的提交，运行测试，再构建和发布 MSI 与校验清单。普通分支推送不会发版；用带附注 Tag 的正文填写中文发布说明。也可在 Actions 手动启动工作流，只构建 `0.0.0` 验证包，不创建 Release。

## 图片鸣谢

界面图由应用离线渲染。示例照片来自 Pexels：[小狗](https://images.pexels.com/photos/1108099/pexels-photo-1108099.jpeg?auto=compress&w=1440)、[橘猫](https://images.pexels.com/photos/1170986/pexels-photo-1170986.jpeg?auto=compress&w=1440)、[兔子](https://images.pexels.com/photos/326012/pexels-photo-326012.jpeg?auto=compress&w=1440)，按 [Pexels 许可](https://www.pexels.com/license/) 使用。
