# 杀戮尖塔 2 · Mod 源码合集

Independent Slay the Spire 2 mods and compatibility patches. Build individual projects with .NET 9 and your own Windows game installation. No game files or third-party artwork are bundled.

每个 Mod 都能单独构建。首次使用建议只装需要的项目。下表版本对应本次公开的源码，编译基线为 Windows 版 v0.115.0。

| 项目 | 版本 | 用途与依赖 |
| --- | --- | --- |
| [开局手牌整理](mods/OpeningHand) | 0.1.13 | 按类型与费用整理手牌，可选自动整理、快捷键和费用变化闪烁。 |
| [角色胜率统计](mods/RunWinRates) | 1.1.1 | 从本地战绩计算胜率，可按角色、进阶、模式和联机情况筛选。 |
| [本场伤害](mods/LocalCombatDamage) | 1.1.1 | 可拖动的单场与整局伤害排名，统计只保存在内存中。 |
| [战斗急速](mods/LocalCombatTurbo) | 1.0.7 | 缩短战斗演出、卡牌移动和顿帧。 |
| [大量复制优化](mods/ClonePerformance) | 1.1.1 | 分批处理篝火复制，减少大牌组战斗校验时的重复计算。 |
| [Mod 设置](mods/Sts2ModSettings) | 1.0.0 | 在选人界面管理已接入的设置。可搭配开局手牌整理，目录内有接入示例。 |
| [手牌显示诊断](mods/HandVisibilityProbe) | 1.6.0 | Ctrl+Shift+F8 保存卡牌显示状态到 DLL 旁的 HandVisibilityProbe.log。分享日志前请检查内容。 |
| [启动去重](mods/CloudStartupDedup) | 1.0.1 | Steam 云同步关闭时，跳过内容与同步状态均相同的历史战绩缓存重写。 |
| [卡牌升级接口兼容](mods/CardUpgradeCompatPatch) | 1.0.0 | 在内存中适配旧 Mod 的升级与降级调用，需在受影响的 Mod 之前加载。 |
| [东方先古联机兼容](mods/TouhouAncients115Compat) | 1.0.1 | 需要另装 TouhouAncients，针对 0.20.5 的投票、场景路径和优质附魔费用问题。联机各方请统一版本。 |

## 构建与安装

安装 .NET 9 SDK。用 PowerShell 在仓库根目录执行下面的命令，将游戏目录替换成实际路径。该目录下应有 `data_sts2_windows_x86_64`，其中包含游戏、GodotSharp、Harmony 等程序集。

```powershell
$env:STS2_GAME_DIR = 'C:\Games\Slay the Spire 2'
$mod = 'OpeningHand'
dotnet build "./mods/$mod" -c Release
```

将 `mods/<项目名>/bin/Release/net9.0/` 下与项目同名的 DLL 和 JSON 放到游戏目录的 `mods/<项目名>/`，重启游戏并启用。请避免同时加载同 ID 的工坊版和本地版。游戏更新后内部接口可能变化，涉及存档的 Mod 建议先备份存档。

## 测试

前两项使用合成样本。第三项需要先构建 OpeningHand，并使用同一游戏版本的程序集检查设置迁移和 Harmony 挂钩。

```powershell
dotnet run --project tests/OpeningHand -c Release
dotnet run --project tests/RunWinRates -c Release
dotnet run --project tests/OpeningHand -c Release -- --probe "$env:STS2_GAME_DIR/data_sts2_windows_x86_64" "./mods/OpeningHand/bin/Release/net9.0/OpeningHand.dll"
```

## 需要自备资源的组件

以下两项只提供 C# 代码，可用上面的构建命令将项目路径改为对应目录。它们没有随附安装清单或美术资源。

- [遗物图集兼容](components/RelicCompatibility) 从当前游戏图集读取裁切位置，配合 anaertailin_Kira 的原版 relic_correct_Ver.1.1 资源使用。
- [卡图适配](components/PrivateCARDS) 通过 `res://private_cards_index.txt` 映射自备图像。每行用竖线分隔卡图键与 Godot 资源路径，键的处理见 NormalizeSpriteKey。

## 离线修复工具

这两个工具用于修复旧版动画 API 调用。仅处理自备的原文件副本，输出到新文件。先检查目标版本，保留原件。它们无需作为 Mod 加载。

- [MerchantPotionFix](tools/MerchantPotionFix) 针对 Merchant2CuteII 1.4.1。运行 `dotnet run --project tools/MerchantPotionFix -c Release -- <原始DLL> <游戏sts2.dll> <新DLL路径>`，路径含空格时请加引号。
- [NecrobinderFix](tools/NecrobinderFix) 针对 Booba-Necrobinder-Mod 1.0.7。先运行 `dotnet restore tools/MerchantPotionFix` 获取 Mono.Cecil。在脚本旁的 original 目录放入 Booba-Necrobinder-Mod.dll，执行 `./tools/NecrobinderFix/patch.ps1 -GameDirPath $env:STS2_GAME_DIR`。结果保存在脚本旁的 output 目录。

## 许可

本仓库原创代码与文档按 [MIT](LICENSE) 发布。游戏、第三方 Mod、素材及外部依赖由各自权利人提供，其许可另行适用。本项目与 Mega Crit 无隶属关系。
