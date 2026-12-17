# Plain Craft Launcher (PCL) Blending

PCL-Blending 是基于 Plain Craft Launcher 的第三方 Windows 启动器。原作作者为龙腾猫跃。[支持原作者](https://meloong.com/afd/a/LTCat)

## 使用

Windows x64 用户可直接下载并双击 `PCL-Blending.exe`。ZIP 内也只包含同一个 EXE。运行库与插件引擎内置。第一次运行会按使用情况创建设置和日志目录。现有用户可退出启动器后替换原目录中的 EXE，以便继续使用原有配置和游戏文件。

[GitHub 发行包](https://github.com/basvey1/PCL-Blending/releases)

- **打开游戏目录**：在启动页打开「实例设置」，在实例概览中点「版本文件夹」。存档和模组也有各自的文件夹入口。
- **切换界面**：打开「设置 → 个性化」，在现代工作台与经典界面之间切换。两个界面共享实例和设置。
- **同步正版账号**：如果本机的官方 PCL 保存了正版登录，且 PCL-Blending 尚未登录正版账号，启动后可在右下角点「立即同步」。选择「忽略」会关闭本次提示。原会话失效时，请在原 PCL 重新登录后重试。
- **整包差异更新**：在实例设置中打开整包更新。对存在安装来源记录的实例，沿用 Living Fork 的来源匹配、变更预览、冲突保护、差异下载和事务回滚。
- **插件**：在经典界面的顶部导航或现代工作台的右上角点击「插件」。可以导入 `.pclx` 或 `.zip`，从插件链接或兼容目录安装、启用、停用、卸载与更新。加载在重新启动时发生。如需排查启动问题，可在当前会话将 `PCL_BLENDING_SAFE_MODE` 设置为 `1` 后启动。
- **CEX 模组诊断**：点击顶部「模组诊断」，用当前实例或选择的 mods 文件夹扫描缺失依赖、重复 ID 和无法识别的 JAR，可复制报告。诊断只读取文件。
- **其他功能**：现代和经典界面均保留 Living Fork v1.7.1 的原有实现，包含实例资源、收藏、整合包导入导出、存档备份、环境还原、皮肤库、游戏日志和运行栈导出等功能。

本构建不配置启动器发布源，整包更新与插件更新照常走各自的数据来源。Nex 插件若依赖 Nex 专有界面类型或内部方法签名，兼容性取决于对应目标是否存在。微软登录及 CurseForge 等服务使用各自的授权配置，源码没有附带上游的发行凭据。

## 来源

- [Living Fork v1.7.1](https://github.com/DDZmumo/PCL-Living-Fork/releases/tag/v1.7.1)，提交 `5dd80b7597c4d9b9f473d0c900f3fec088b74416`。使用完整的 Windows 双界面工程和原有业务入口。固定 MeloongCore 子模块为 `c774ae4c85fd94e0eaa171db21e78a65870df19b`。
- [PCL Nex 2026.10.25](https://github.com/PCL-Nex-Developer/PCL2-Nex/releases/tag/v2026.10.25)，提交 `233fdb6232b301b64103ed675c80cb92efd57c43`。复用插件包格式、安装服务、信任与依赖校验、仓库目录、更新和 Mixin 运行时。插件配置和管理入口接入本产品。
- [PCL-CEX v2.16.4](https://github.com/12112-boop/PCL-CEX/releases/tag/v2.16.4)，提交 `937ece09af430dc494cb090042b4df01f95e50c9`。复用 Minecraft 26.1 存档格式规则和 CEX 模组修复工具的本地扫描引擎及报告，接入 Blending 的存档详情和模组诊断。
- [Plain Craft Launcher](https://github.com/Meloong-Git/PCL) 是龙腾猫跃与 PCL 贡献者的原作。Living Fork 继承了原 PCL 的代码、资源与许可。

完整源码同时保留上游署名与许可，见 [NOTICE.md](NOTICE.md)、[LICENSE](LICENSE)、[LICENCE](LICENCE)、[第三方声明](THIRD-PARTY-NOTICES.md) 与 [Nex Apache 许可证](Nex/LICENSE) 与 [CEX 应用许可](CEX-LICENCE)。

## 构建

在本目录用 Windows 和 .NET 10 SDK 执行

```powershell
./scripts/Build-ModernRelease.ps1 -Configuration Release -NativePayload -OfficialRelease -OutputPath "../dist/PCL-Blending/windows-x64"
```

将发布产物 `LivingPCL.exe` 命名为 `PCL-Blending.exe` 即可分发。


## 验证

- 发布目录中的 Windows x64 程序已冷启动并打开标题为 PCL-Blending 的窗口，插件加载服务已完成初始化。
- Living Fork 的 8 组定向回归通过，覆盖双界面切换、实例与音乐交接、整包差异更新、存档备份和本地功能。
- Nex 的 82 项定向测试通过，覆盖插件加载与回滚、兼容性、依赖及插件包校验。依赖 IL 布局的测试夹具关闭了编译优化，未来版本用例与当前核心版本对齐。
- 独立存档样本通过旧格式及 Minecraft 26.1 格式测试，核对了出生点、难度、难度锁定、极限模式和外置种子。


