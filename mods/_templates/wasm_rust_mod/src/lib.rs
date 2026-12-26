#![no_std]

//! Rainy Day Reserve. Once every 30 game days, request a modest debt
//! repayment from the player's surplus. All amounts are in game billions.
//! Try changing these three values first.
const RESERVE_SHARE_OF_GDP: f64 = 0.02;
const SURPLUS_SHARE: f64 = 0.20;
const MAX_PAYMENT: f64 = 5.0;

#[panic_handler]
fn panic(_: &core::panic::PanicInfo) -> ! {
    core::arch::wasm32::unreachable()
}

#[link(wasm_import_module = "dof")]
extern "C" {
    fn get_player_tag(out: *mut u8, capacity: i32) -> i32;
    fn feature_enabled(name: *const u8, len: i32) -> i32;
    fn get_treasury(tag: *const u8, len: i32) -> f64;
    fn get_gdp(tag: *const u8, len: i32) -> f64;
    fn get_public_debt(tag: *const u8, len: i32) -> f64;
    fn state_get_number(key: *const u8, len: i32, fallback: f64) -> f64;
    fn state_set_number(key: *const u8, len: i32, value: f64) -> i32;
    fn cmd_manage_debt(
        tag: *const u8,
        len: i32,
        action: *const u8,
        action_len: i32,
        amount: f64,
    ) -> i32;
    fn log(message: *const u8, len: i32);
}

fn record(key: &str, value: f64) {
    unsafe {
        state_set_number(key.as_ptr(), key.len() as i32, value);
    }
}

fn count(key: &str) {
    let previous = unsafe { state_get_number(key.as_ptr(), key.len() as i32, 0.0) };
    record(key, previous + 1.0);
}

#[no_mangle]
pub extern "C" fn dof_api_version() -> i32 {
    1
}

#[no_mangle]
pub extern "C" fn dof_on_campaign_init() {
    record("days", 0.0);
    record("requests", 0.0);
}

#[no_mangle]
pub extern "C" fn dof_on_campaign_loaded() {
    // The host has already restored our keys. Never repeat the initial setup.
    let message = "Rainy Day Reserve resumed";
    unsafe {
        log(message.as_ptr(), message.len() as i32);
    }
}

#[no_mangle]
pub extern "C" fn dof_on_day(day: i32) {
    count("days");
    if day <= 0 || (day - 1) % 30 != 0 {
        return;
    }

    let feature = "public_debt";
    if unsafe { feature_enabled(feature.as_ptr(), feature.len() as i32) } == 0 {
        return;
    }

    let mut tag = [0u8; 64];
    let len = unsafe { get_player_tag(tag.as_mut_ptr(), tag.len() as i32) };
    if len <= 0 {
        return;
    }

    let cash = unsafe { get_treasury(tag.as_ptr(), len) };
    let gdp = unsafe { get_gdp(tag.as_ptr(), len) };
    let debt = unsafe { get_public_debt(tag.as_ptr(), len) };
    let surplus = cash - gdp * RESERVE_SHARE_OF_GDP;
    if debt <= 0.0 || surplus <= 0.0 {
        return;
    }
    let amount = (surplus * SURPLUS_SHARE).min(debt).min(MAX_PAYMENT);
    if amount < 0.01 {
        return;
    }

    // The game checks the order again when applying it. Count requests, not
    // completed payments. A mod must never subtract the money a second time.
    let action = "repay";
    let queued = unsafe {
        cmd_manage_debt(
            tag.as_ptr(),
            len,
            action.as_ptr(),
            action.len() as i32,
            amount,
        )
    };
    if queued == 1 {
        count("requests");
        record("last_request", amount);
    }
}
