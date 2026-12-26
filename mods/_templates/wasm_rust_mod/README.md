# Rainy Day Reserve · Резерв на чёрный день

A small Rust mod for Deal or Force. On game day 1 and every 30 days thereafter, it asks the player's country to repay part of its public debt. It leaves 2% of GDP in reserve and requests 20% of the remaining cash, up to 5 billion or the outstanding debt. If the country has no surplus, no debt or no public debt mechanic, no request is sent.

## Build and try it

1. Use a Rust toolchain with the `wasm32-unknown-unknown` target already installed.
2. Run the command below from this folder. Pick a **new folder** outside the project. PowerShell builds offline in a temporary directory.
3. Put the resulting `rainy_day_reserve` folder under the game's mods directory. Enable it explicitly in the mod manager, then start a single-player campaign.
4. Look at the treasury and public debt before and after the first order is processed. The normal campaign rules decide whether to pay. The mod also counts days and requests in the save.
5. On day 1, open **Settings → Mods → This campaign → Details**. If the repayment qualified, the last call lists **Manage debt**. Press **Refresh** to inspect another day. If the code stops, choose **Turn off this mod** and restart. Your save keeps its counters.

```powershell
./build.ps1 -Destination "$HOME/Documents/rainy_day_reserve"
```

With Cargo alone, build a **copy** of this folder using `cargo build --offline --release --target wasm32-unknown-unknown`. Put `target/wasm32-unknown-unknown/release/rainy_day_reserve.wasm` under `corecode/` next to the package manifest.

Change `RESERVE_SHARE_OF_GDP`, `SURPLUS_SHARE` or `MAX_PAYMENT` at the top of [src/lib.rs](src/lib.rs) and rebuild. The script keeps an existing matching manifest. Give your own mod a unique ID so its saved values stay separate.

## Русский

Мод помогает погашать госдолг страны игрока. В первый день и затем каждые 30 дней он проверяет казну. Если денег больше 2% ВВП, мод предлагает направить на погашение 20% излишка, максимум 5 миллиардов и не больше остатка долга. При нулевом долге, нехватке средств или отключённой механике долга заявок не будет.

1. Понадобится Rust с установленной целью `wasm32-unknown-unknown`.
2. Выполни команду PowerShell выше из папки шаблона. Выбери **новую папку** вне проекта. Скрипт собирает мод без сети во временном каталоге.
3. Перенеси полученную папку `rainy_day_reserve` в папку модов игры. Включи мод в менеджере и начни одиночную партию.
4. Сравни казну и долг до и после обработки первой заявки. Игра проверит условия выплаты по обычным правилам. Счётчики дней и заявок сохраняются вместе с партией.
5. В первый день открой **Настройки → Моды → В этой партии → Подробнее**. Если заявка принята, среди команд последнего вызова появится **Управление долгом**. Нажми **Обновить**, чтобы проверить другой день. При остановке кода нажми **Отключить мод** и перезапусти игру. Счётчики останутся в сохранении.

Меняй первые три константы в [src/lib.rs](src/lib.rs) и пересобирай пример. Существующий манифест с тем же идентификатором и путём останется на месте. Для собственного мода выбери новый идентификатор. Подробнее в [описании API](../../../docs/WASM_MODDING_0_12_RU.md).
