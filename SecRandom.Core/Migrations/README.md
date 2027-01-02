# 自动迁移索引

按旧数据的类型找实现。启动、恢复备份和首次读取有各自的触发条件，放在同一目录的迁移也会在不同时间执行。

| 目录 | 负责的旧数据 | 触发时机 |
| --- | --- | --- |
| [Configuration](Configuration/) | [主配置](Configuration/MainConfigModel.Migration.cs)、[抽取字段映射](Configuration/DrawSettingsJson.cs)、[受保护操作](Configuration/SecuritySettingsConfig.Migration.cs)、[常规与隐私](Configuration/GeneralSettings.Migration.cs)、[背景音乐循环](Configuration/MoreSettingsConfig.Migration.cs)、[更新设置](Configuration/UpdateSettingsConfig.Migration.cs)、[通知渠道和全屏](Configuration/NotificationSettings.Migration.cs)、[快抽结果显示](Configuration/ResultPresentation.Migration.cs) | 反序列化设置时接收旧字段，读取完成后补齐新值。 |
| [Rosters](Rosters/) | [单份名单的 JSON 和 SQLite](Rosters/ProfileRosterDatabase.LegacyProfiles.cs)、[旧双库与归档转换](Rosters/ProfileRosterDatabase.SplitDatabase.cs)、[缺失的名单规则](Rosters/ProfileRosterDatabase.Rules.cs) | 启动及恢复备份时合并名单，补齐规则。`ImportActiveSchedules` 将使用旧版组合方式的名单所启用的安排复制到名单附加设置，沿用进度 ID，已有安排不覆盖。读取单份名单时也可补迁。 |
| [History](History/) | [启动扫描](History/LegacyHistoryMigrationService.cs)、[历史 JSON 导入 SQLite](History/ProfileHistoryDatabase.Migration.cs) | 启动、读取档案或恢复备份时处理。已有历史数据库时跳过导入。 |
| [Draw](Draw/) | [历史和临时记录路径](Draw/DrawFileMigration.cs)、[按筛选条件拆分的计数](Draw/DrawTemporaryRecordService.Migration.cs)、[编排名单、进度和旧顺序](Draw/OrchestrationStore.Migration.cs) | 启动和归档转换时整理路径，读写抽取状态时处理对应数据。 |
| [Statistics](Statistics/) | [历史累计值和随机数概览](Statistics/OverviewStatisticsService.Migration.cs)、[独立随机数统计](Statistics/RandomNumberStatisticsService.Migration.cs) | 初始化概览时按迁移标记导入，防止清空后又从旧数据恢复。独立统计服务在目标文件缺失时检查旧文件。 |
| [Notifications](Notifications/) | [全屏文案库](Notifications/TextLibraryService.Migration.cs) | 初始化文案库且数据库缺失时校验并导入 `library.json`。 |

## 启动和备份恢复

[ProfileMigrations.cs](ProfileMigrations.cs) 组织跨服务的执行顺序。

- [ProfileService](../Services/Profiles/ProfileService.cs) 启动时调用 `OnStartup`，先整理历史和临时记录路径，再导入两种名单、补齐规则，最后由服务选择当前名单。
- [DataArchiveService](../Services/Archive/DataArchiveService.cs) 校验备份后调用 `PrepareArchive`，在暂存区转换旧名单库并检查文件冲突。提交后调用 `AfterArchiveCommit` 导入旧名单、历史和编排数据。恢复了名单时，等设置重载后再调用 `MigrateRosterRules`。
- `MigrateQuickDrawDefault` 在启动或恢复备份时检查闪抽的 `default_list`。旧配置缺少该键时，按名单管理顺序选中第一份名单，空目录选中随机数。任一布局读取失败时推迟迁移。已有完整键时保留手动选择。

## 备份和重试

- 旧双库在提交后移到 `backup/recovery/draw/`。单份名单的回滚副本放在 `database/list/draw_list/`，编排 JSON 的副本留在原目录。两者共用 [MigrationBackup.cs](MigrationBackup.cs)，同名副本内容一致时复用，内容不同时追加编号。
- 历史 JSON 导入成功后保留已有的 `.json.migrated` 副本。文案库创建成功后尝试改名，目标已存在时保留原文件并记录警告。随机数统计沿用覆盖旧副本的策略。

## 添加迁移

按数据类型放进对应子目录。需要访问模型或服务私有成员时，用原命名空间的 `partial` 文件拆分，保留原有的加载入口。只在需要跨服务排序时修改 `ProfileMigrations`。为旧格式、重复执行和失败后的数据保留补充测试。

跨项目的入口仍由各自模块维护。

- Shared 负责[数据目录布局升级](../../SecRandom.Shared/DataRoot/DataStorageLayout.cs)和[旧成员标识匹配](../../SecRandom.Shared/Models/Profile/ProfileRecordIdentity.cs)。
- 应用层负责[设备标识](../../SecRandom/Services/Config/DeviceUuidStore.cs)、[安全设置](../../SecRandom/Services/Security/SecuritySettingsStore.cs)、[教程状态](../../SecRandom/Services/Guide/GuideService.cs)和[控制面地址](../../SecRandom/Services/ControlPlane/ControlPlaneEndpointStore.cs)。
- 用户主动更换数据目录的复制、校验和回滚流程见 [Services/DataRoot](../Services/DataRoot/)。
