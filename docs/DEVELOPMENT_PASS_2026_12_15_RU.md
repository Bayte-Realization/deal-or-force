# Проход разработки — 15 декабря 2026 (PortAlpha 0.11.0.0)

Интеграция Wave 2, исправления детерминизма и расчётной стабильности, доводка мобильного интерфейса (проверка Galaxy S22 и исправление белого глобуса), выпуск **PortAlpha 0.11.0.0** (Android `versionCode 33`, `Godot 4.8-stable` / `.NET 10`).

Смежные отчёты за этот проход:
- [Сводка проверки на Galaxy S22 (15 декабря)](ANDROID_RECRUITMENT_SCENARIOS_2026_12_15_RU.md)
- [Отчёт по локальным инструментам Codex и аудиту 12 языков (14 декабря)](DEVELOPMENT_PASS_2026_12_14_RU.md)
- [Список изменений 0.11.0.0 (RU)](CHANGELOG_0.11.0.0_RU.md) · [Changelog 0.11.0.0 (EN)](CHANGELOG_0.11.0.0_EN.md)

## 1. Интеграция Wave 1 и ключевые исправления

1. **SoA-население, нативные ядра и детерминизм**:
   - Объединены ветки `rust-soa-core`, `sim-econ-nukes-data`, `ui-draft-a-refresh` и `android-play-gfx`, замкнуты швы `EconomyCore` ↔ `PopulationSoA` / `NativeEconomyDemoKernels`, `BudgetBreakdownAdapter`, `ConstructionRoiHelper`, `NuclearTargetingHelper`, дисклеймер чувствительных событий в `MainMenuScene`, автосохранение при сворачивании и сброс кэшей флагов/иконок на Android через `GodotPlatformBridge`.
   - `PopulationSoA`: исправлена атомарная ревизия слотов через `Volatile.Write(ref _stateRevisions[slot], Interlocked.Increment(ref _globalRevision))` и переиспользование экземпляра SoA.
   - `CampaignDiplomacy.JoinWar` (`DiplomacyCore.cs`): добавлен `campaign.MarkWarsChanged()`, а в `SubjectInteractions.cs` и `SeparatePeaceTreaty.cs` — немедленный сброс индекса войн до `RebuildFronts`; без этого индекс `AtWarIndex` на хосте оставался устаревшим при мультиплеерном снимке и вызывал рассинхрон на 6-й день (`SimBench --snapshot-check` в 24-часовом и 1-часовом режимах теперь проходит с кодом `0`).
   - Исправлены регрессии в `DemographicCycle` (`RawStateMapIndex`), отложенной записи батчей `EconomyCore.Weekly`, `AtWarIndex.ActiveWarsList`, паритете соседей `graph.rs` и `ResolveTacticalStrike` (`ProvinceController ?? ProvinceToNation`).
2. **Обновление эталонов 2024 и проверка баланса**:
   - Переблагословлены 365-дневные контрольные точки 2024 года (семена `1` и `42`) с учётом разделения добавленной стоимости/услуг в ВВП, адаптивного масштаба строек, налогов KOR, острова Канхвадо и перебалансировки ядерного сдерживания (`Tools/SimBench/reference/2024-seed1-365.txt`, `2024-seed42-365.txt`, `Scenario2024GoldenTests.cs`, `FingerprintPartsTests.cs`, `PoliticsStepFiveTests.cs`, `save-corpus-2024.json` и `Base2024Seed42DayZero`).
3. **Android, офлайн-сборка и проверка на Galaxy S22**:
   - Исправлена регрессия белого/серого глобуса после разбиения `GlobePresentation`: восстановлено назначение материала сфере `mesh.Material = _globeMaterial;` в `Scripts/gfx/GlobePresentation.MapShaderInit.cs:200` и добавлена проверка наличия активного материала в `ExportVerification`.
   - Исправлен сенсорный интерфейс найма дивизий (`RecruitmentUI`), марш-приказа в одно касание (`ArmyPanelUI`, `TouchTapMode`, `zz_498_army_touch.json`), выбор сценариев на фоне глобуса главного меню; результаты замеров на устройстве SM-S901B описаны в [отчёте S22](ANDROID_RECRUITMENT_SCENARIOS_2026_12_15_RU.md).
   - Сняты сбои `NU1301` (TLS PartialChain при вложенном `dotnet publish` в GodotTools) и `MSB3030` (`DealOrForce.Rules.pdb` в `ExportRelease`): добавлены `<NuGetAudit>false</NuGetAudit>` в `.csproj`/`.fsproj`, привязка `<RuntimeFrameworkVersion>10.0.15</RuntimeFrameworkVersion>` в `DealOrForceAndroid.csproj` и автоматический офлайн-фолбэк на локальный кэш пакетов в `Tools/build-launcher.ps1` и `deal-or-force-android/Tools/build-apk.ps1`.

## 2. Матрица проверок выпуска

| Проверка | Результат | Подробности |
|---|---|---|
| Версия релиза (`Test-ReleaseVersion.ps1`) | **PASS** (`EXIT=0`) | Сверена согласованность `0.11.0.0`, `versionCode 33` и описаний |
| Локализация 12 языков (`audit-localization.ps1 -Fail -Complete ...`) | **PASS** (`EXIT=0`) | `31 019` ключей EN (вкл. `zz_498_army_touch.json`), `100,0%` по всем 12 полным языкам, `0` пропусков/пустых/сломанных подстановок |
| Трёхрежимный детерминизм (`SimBench 60 42 --fingerprint 60`) | **PASS** (побитно) | `MT+Native` == `BDOF_NO_PARALLEL=1` == `DOF_KERNELS_DISABLE=1` (`day0=11798142742401322728`, `day30=2717664562130306072`, `day60=7224628848645864556`) |
| Мультиплеерный снимок (`SimBench --snapshot-check`) | **PASS** (`EXIT=0`) | Суточный (24ч) и почасовой (`SNAP_HOURLY=1`, 240 тиков) прогоны без рассинхрона |
| Эталон 2024 на 365 дней (`SimBench --expect` seed `1`, `42`) | **PASS** (`EXIT=0`) | `GOLDEN_OK 14 fingerprint(s)`; seed 1: `7308325183907440501` / `4616977844476413906` / `9009185578879491556`; seed 42: `11798142742401322728` / `2717664562130306072` / `16640559629949985225` |
| Полный стенд `FormableTests.exe --keep-going` | **PASS** (`EXIT=0`) | `37 924` PASS, `0` FAIL, `KEEP_GOING suites_failed=0` (`tmp_logs/formable_full_01100.log`) |
| Лаунчер (`LauncherTests`) | **PASS** (`EXIT=0`) | `198` проверок (`tmp_logs/launchertests_01100.log`) |
| Платформа Android и регистр путей (`--android-platform-only`, `--case-paths-only`) | **PASS** (`EXIT=0`) | Проверено повторно после правок S22 и белого глобуса |
| Прогон 4 эпох `--soak` (365 дней: `2024`, `1986`, `1854`, `1619`) | **PASS** (`EXIT=0`) | `0` инвариантных сбоев во всех 4 эпохах (`0` предупреждений в `2024`/`1986`/`1619`, `1` экономическое предупреждение в `1854` на 180-й день `>25%` инфляции) |
| Стресс на 1000 стран (`--split-regions 1000 --stress 30 5`) | **PASS** (`EXIT=0`) | `250,36 мс/день`, аллокации `10,51 МБ/день`, пик кучи `361 МБ`, `0` сбоев, цикл save/load `2287 / 1693 мс` (`6,56 МБ`) |
| Экспорт Windows (`Tools/build.ps1`) | **PASS** (`EXIT=0`) | Собрано после правки `01:27:39` (`ExportVerification`: `EXPORT_VERIFY failures=0`, `dof_kernels.dll`, Лаунчер), папка `911,22 МБ`, `.zip` `703,43 МБ` |
| Экспорт Android CoreCLR APK (`versionCode 33`) | **PASS** (`EXIT=0`) | Пересобран после правки `01:27:39`, `466,32 МБ`, `VERIFY_STORED`: `audio_stored=114/114`, `ctex_stored=4505/4505`, `so_16k=12/12`, `failures=0` |
| Экспорт Google Play Release AAB (`versionCode 33`) | **PASS** (`EXIT=0`) | Собран после правки `01:27:39` (`404,33 МБ`: `base` `75,60 МБ < 200 МБ`, `:assetPackInstallTime` `324,59 МБ`, R8 `classes.dex` `606 876 Б` + `mapping.txt` `2,54 МБ`, CoreCLR `10.0.15`, `ELF_16KB checked=10 bad=[]`) |

## 3. Артефакты сборки в `C:\Билды DoF (DiskC)`

- `Deal or Force PortAlpha 0.11.0.0-win64\` (`911,22 МБ`) и `Deal or Force PortAlpha 0.11.0.0-win64.zip` (`703,43 МБ`)
- `Deal or Force PortAlpha 0.11.0.0-android\Deal or Force.apk` (`466,32 МБ`)
- `Deal or Force PortAlpha 0.11.0.0-android\Deal or Force.aab` (`404,33 МБ`) и `mapping.txt` (`2,54 МБ`) — для загрузки в Google Play подписать через `Tools\build-play.ps1` с рабочим `upload.keystore`.
