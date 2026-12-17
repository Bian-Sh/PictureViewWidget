# 看图挂件

一个 C# / WPF 无边框本地看图挂件。Windows x64 自包含发布包无需另装 .NET；直接启动 `PictureViewWidget.exe`。首次启动显示内置色卡和相机提示，在图面上右键点击「选择图片文件夹」即可开始浏览。

| 操作 | 动作 |
| --- | --- |
| 以光标为中心缩放图片 | 在图面上滚动鼠标 |
| 平移放大的图片 | 图面上按住左键拖动 |
| 用小地图选取取景位置 | 在右下小地图悬停预览，点击确认，或按住左键实时拖动 |
| 框选放大 | `Alt` + 左键拖动；`Esc` 取消 |
| 重置取景 | `Home`，或图面右键菜单 |
| 上一张、下一张 | 左右箭头按钮，或窗口聚焦时按左右方向键 |
| 移动挂件 | 底部横杆左键拖动，或在挂件上按下鼠标中键拖动 |
| 调整挂件大小 | 拖动悬停时显示在画布右下角的点阵拖柄 |
| 再开一个挂件 | `Ctrl+N`，或右键菜单 |
| 相册设置 | `Ctrl+,`，或右键菜单 |
| 切换界面语言 | 右键菜单「界面语言」，支持简体中文、English、日本語、繁體中文 |
| 关闭或退出挂件 | 点横杆右侧圆点，或按 `Ctrl+W`；在挂件中央确认关闭当前或退出所有 |

鼠标在图上时暂停轮播，离开后从头计时。相册可以分别设置递归、排除文件和轮播秒数。排除不删文件，还能从右键菜单重新打开已关闭的相册，或退出应用并保存所有仍打开的窗口。

相册文件表格支持左侧拖选、`Shift` 选区间、`Ctrl` 跳选和再次单击取消。工具栏的「全选」「反选」改变选中行，`空格` 切换选中行的排除勾选，点击「保存」后生效。文件名和排除列可双向排序；打不开的图片在文件名下标注。裁剪列显示按当前挂件尺寸计算的实际倍率和已保存的相对倍率，悬停可查看原图像素范围。

单选后可在资源管理器中定位并选中文件。删除须确认，只将文件移入 Windows 回收站；删除立即生效，不受取消相册设置影响。

已验收的格式包括 JPEG、PNG、BMP、GIF、TIFF、ICO、WebP、AVIF 和 QOI。也会尝试解码候选照片格式如 HEIF、PSD、JPEG XL 与部分 RAW；实际解码能力取决于文件编码和随包解码器。动图与多页图像只显示首帧或首页。不可读的文件会跳过，文件预览会标记「无法打开」。原图超大时，预览图会等比例降采样；应用不会改写源文件。

相册配置保存在 `%LOCALAPPDATA%\PictureViewWidget\albums.json`。随 Windows 登录启动默认关闭；开启前请将应用放在固定位置。离线验收可用 `PictureViewWidget.exe --data-dir <独立目录>`，不共享个人相册，也不修改系统启动项。

## 开发

使用 .NET 10 SDK，在 Windows 上运行：

```powershell
dotnet test PictureViewWidget.slnx
dotnet run --project src/PictureViewWidget
dotnet publish src/PictureViewWidget -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```
