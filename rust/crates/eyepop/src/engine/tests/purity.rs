use std::path::PathBuf;

/// The parts of the standard library the core may name. None does I/O or reads a clock, the environment or a random source.
const ALLOWED: [&str; 13] = [
    "collections::HashMap",
    "error::Error",
    "fmt",
    "fmt::Debug",
    "fmt::Formatter",
    "fmt::Result",
    "mem::take",
    "net::Ipv4Addr",
    "net::Ipv6Addr",
    "sync::Arc",
    "time::Duration",
    "time::SystemTime",
    "time::UNIX_EPOCH",
];
const FORBIDDEN: [&str; 9] = [
    "::now(",
    ".elapsed(",
    "RandomState",
    "print!",
    "println!",
    "eprint!",
    "eprintln!",
    "dbg!",
    "include_",
];

/// The paths of `std` a source names, with a braced list spelled out.
fn std_paths(source: &str) -> Vec<String> {
    let is_path = |c: char| c.is_alphanumeric() || c == '_' || c == ':';
    let mut paths = Vec::new();
    for (at, _) in source.match_indices("std::") {
        let rest = &source[at + "std::".len()..];
        let path = &rest[..rest.find(|c| !is_path(c)).unwrap_or(rest.len())];
        match rest[path.len()..].strip_prefix('{') {
            Some(list) => {
                let names = list.split('}').next().unwrap().split(',');
                paths.extend(
                    names
                        .map(str::trim)
                        .filter(|name| !name.is_empty())
                        .map(|name| format!("{path}{name}")),
                );
            }
            None => paths.push(path.to_string()),
        }
    }
    paths
}

fn offences(source: &str) -> Vec<String> {
    let mut found: Vec<String> = std_paths(source)
        .into_iter()
        .filter(|path| !ALLOWED.contains(&path.as_str()))
        .collect();
    found.extend(
        FORBIDDEN
            .iter()
            .filter(|word| source.contains(**word))
            .map(|word| word.to_string()),
    );
    found
}

#[test]
fn no_module_of_the_core_does_io_or_reads_a_clock_the_environment_or_a_random_source() {
    let directory = PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("src/engine");
    let sources: Vec<PathBuf> = std::fs::read_dir(directory)
        .unwrap()
        .map(|entry| entry.unwrap().path())
        .filter(|path| path.is_file())
        .collect();
    assert!(sources.len() > 20);

    for path in sources {
        let source = std::fs::read_to_string(&path).unwrap();
        assert_eq!(
            offences(&source),
            Vec::<String>::new(),
            "{}",
            path.display()
        );
    }
}

#[test]
fn the_scan_finds_a_clock_a_file_and_a_socket() {
    assert_eq!(offences("let now = SystemTime::now();"), ["::now("]);
    assert_eq!(offences("std::fs::read(path)"), ["fs::read"]);
    assert_eq!(
        offences("use std::net::{Ipv4Addr, TcpStream};"),
        ["net::TcpStream"]
    );
}
