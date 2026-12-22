use std::time::{Duration, SystemTime, UNIX_EPOCH};

const WEEKDAYS: [&str; 7] = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
const MONTHS: [&str; 12] = [
    "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec",
];
const DAYS_BEFORE_1970: u64 = 719_162;
/// An `Instant` counts signed 64-bit seconds on some systems, so a longer wait could not be added to one.
const LONGEST: Duration = Duration::from_secs(u64::MAX / 4);

/// The wait a `Retry-After` header asks for: delta-seconds or an IMF-fixdate exactly as RFC 9110 writes it. Anything else is no
/// hint. The backoff caps the result.
pub(crate) fn parse(value: Option<&str>, now: SystemTime) -> Option<Duration> {
    let text = value?.trim_matches([' ', '\t']);
    if !text.is_empty() && text.bytes().all(|b| b.is_ascii_digit()) {
        return Some(
            text.parse()
                .map_or(LONGEST, |seconds| LONGEST.min(Duration::from_secs(seconds))),
        );
    }
    Some(
        imf_fixdate(text)?
            .duration_since(now)
            .unwrap_or(Duration::ZERO),
    )
}

fn imf_fixdate(text: &str) -> Option<SystemTime> {
    let fields: Vec<&str> = text.split(' ').collect();
    let [weekday, day, month, year, time, "GMT"] = fields.as_slice() else {
        return None;
    };
    let clock: Vec<&str> = time.split(':').collect();
    let [hour, minute, second] = clock.as_slice() else {
        return None;
    };
    let days = days_since_year_one(
        digits(year, 4)?,
        MONTHS.iter().position(|name| name == month)?,
        digits(day, 2)?,
    )?;
    if weekday.strip_suffix(',')
        != WEEKDAYS
            .iter()
            .cycle()
            .nth(usize::try_from(days % 7).ok()?)
            .copied()
    {
        return None;
    }
    let (hour, minute, second) = (digits(hour, 2)?, digits(minute, 2)?, digits(second, 2)?);
    if hour > 23 || minute > 59 || second > 59 {
        return None;
    }
    // A date before 1970 is in the past for any clock, so it may count as 1970.
    let Some(days) = days.checked_sub(DAYS_BEFORE_1970) else {
        return Some(UNIX_EPOCH);
    };
    let since_1970 = Duration::from_hours(24)
        .saturating_mul(u32::try_from(days).ok()?)
        .saturating_add(Duration::from_hours(hour))
        .saturating_add(Duration::from_mins(minute))
        .saturating_add(Duration::from_secs(second));
    UNIX_EPOCH.checked_add(since_1970)
}

fn digits(text: &str, width: usize) -> Option<u64> {
    (text.len() == width && text.bytes().all(|b| b.is_ascii_digit()))
        .then(|| text.parse().ok())
        .flatten()
}

/// Days from Monday 1 January of the year 1. The month counts from 0.
fn days_since_year_one(year: u64, month: usize, day: u64) -> Option<u64> {
    let lengths = month_lengths(year);
    if year == 0 || day == 0 || day > *lengths.get(month)? {
        return None;
    }
    let years: u64 = (1..year)
        .map(|y| month_lengths(y).iter().sum::<u64>())
        .sum();
    let months: u64 = lengths.iter().take(month).sum();
    Some(
        years
            .saturating_add(months)
            .saturating_add(day.saturating_sub(1)),
    )
}

fn month_lengths(year: u64) -> [u64; 12] {
    let leap = year.is_multiple_of(4) && (!year.is_multiple_of(100) || year.is_multiple_of(400));
    [
        31,
        if leap { 29 } else { 28 },
        31,
        30,
        31,
        30,
        31,
        31,
        30,
        31,
        30,
        31,
    ]
}
