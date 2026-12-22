use super::fixtures::{self, millis, text};
use crate::engine::retry_after::parse;
use serde_json::Value;
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

#[test]
fn every_retry_after_case_has_its_stated_delay() {
    fixtures::replay(&fixtures::load("retryAfter.json"), outcome);
}

fn outcome(case: &Value) -> Result<(), String> {
    let got = parse(case["value"].as_str(), instant(&text(&case["now"])));

    let want = millis(&case["delayMs"]);
    if got == want {
        Ok(())
    } else {
        Err(format!("parsed to {got:?}, want {want:?}"))
    }
}

fn instant(iso: &str) -> SystemTime {
    let numbers: Vec<i64> = iso
        .trim_end_matches('Z')
        .split(['-', 'T', ':'])
        .map(|n| n.parse().unwrap())
        .collect();
    let [year, month, day, hour, minute, second] = numbers[..] else {
        panic!("{iso} is not a UTC instant");
    };
    // The civil-date algorithm that counts years from March, so it shares nothing with the parser under test.
    let year = if month <= 2 { year - 1 } else { year };
    let day_of_year = (153 * ((month + 9) % 12) + 2) / 5 + day - 1;
    let days = 365 * year + year / 4 - year / 100 + year / 400 + day_of_year - 719_468;
    let seconds = ((days * 24 + hour) * 60 + minute) * 60 + second;
    UNIX_EPOCH + Duration::from_secs(u64::try_from(seconds).unwrap())
}

// The fixture states every other value in milliseconds, which cannot hold a number this large.
#[test]
fn the_longest_wait_can_still_be_added_to_a_duration_and_to_an_instant() {
    for seconds in [
        "9223372036854775807",
        "18446744073709551615",
        "18446744073709551616",
        "123456789012345678901234567890",
    ] {
        let wait = parse(Some(seconds), UNIX_EPOCH).unwrap();

        assert_eq!(wait, Duration::from_secs(u64::MAX / 4), "{seconds}");
        assert!(wait.checked_add(wait).is_some());
        assert!(Instant::now().checked_add(wait).is_some());
    }
}

#[test]
fn a_date_that_no_calendar_or_clock_has_is_no_hint() {
    let dates = [
        "Sun, 29 Feb 2026 00:00:00 GMT",
        "Sat, 00 Jan 2026 00:00:00 GMT",
        "Thu, 01 Jan 2026 24:00:00 GMT",
        "Thu, 01 Jan 2026 00:60:00 GMT",
        "Thu, 01 Jan 2026 00:00:60 GMT",
        "Thu, 01 Jan 2026 00:00:00 GMT GMT",
        "Thu,  01 Jan 2026 00:00:00 GMT",
        "Thu, +1 Jan 2026 00:00:00 GMT",
        "Sat, 01 Jan 0000 00:00:00 GMT",
    ];
    for date in dates {
        assert_eq!(parse(Some(date), UNIX_EPOCH), None, "{date}");
    }
}

#[test]
fn a_leap_day_is_read_and_a_date_before_1970_is_no_wait() {
    let leap_day = parse(
        Some("Tue, 29 Feb 2028 12:00:00 GMT"),
        instant("2028-02-29T00:00:00Z"),
    );
    let long_ago = parse(Some("Wed, 31 Dec 1969 23:59:59 GMT"), UNIX_EPOCH);

    assert_eq!(leap_day, Some(Duration::from_hours(12)));
    assert_eq!(long_ago, Some(Duration::ZERO));
}
