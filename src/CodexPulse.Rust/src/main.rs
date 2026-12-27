#![cfg_attr(all(windows, not(test)), windows_subsystem = "windows")]

mod catalog;
mod model;
mod mount;
mod paint;
mod reader;
mod shell;

use std::ffi::OsString;
use std::path::PathBuf;

#[derive(Debug)]
pub enum Source {
    Demo,
    File(PathBuf),
    Local,
    Follow,
}

#[derive(Debug)]
pub struct Options {
    pub source: Source,
    pub attach: bool,
    pub dark: bool,
}

const HELP: &str = "Codex Pulse · Rust\n    --demo           使用独立合成数据（默认）\n    --file PATH      只读指定的 JSONL 会话\n    --local          只读本机 Codex 数据\n    --attach         跟随前台 Codex，缺少来源参数时按宿主读取本机数据\n                     在托盘选择“打开本机记录”可切换到独立本机视图\n    --dark           初始显示深色主题\n    --help           显示帮助";

fn options(args: impl IntoIterator<Item = OsString>) -> Result<Option<Options>, String> {
    let mut source = None;
    let mut attach = false;
    let mut dark = false;
    let mut args = args.into_iter();
    while let Some(arg) = args.next() {
        let next_source = match arg.to_str() {
            Some("--demo") => Some(Source::Demo),
            Some("--file") => Some(Source::File(PathBuf::from(
                args.next().ok_or("--file 缺少路径")?,
            ))),
            Some("--local") => Some(Source::Local),
            Some("--attach") => {
                attach = true;
                None
            }
            Some("--dark") => {
                dark = true;
                None
            }
            Some("--help" | "-h") => return Ok(None),
            _ => return Err(format!("无法识别的参数 {:?}", arg)),
        };
        if let Some(next_source) = next_source {
            if source.is_some() {
                return Err("请仅指定一种数据来源".into());
            }
            source = Some(next_source);
        }
    }
    let source = source.unwrap_or(if attach { Source::Follow } else { Source::Demo });
    Ok(Some(Options {
        source,
        attach,
        dark,
    }))
}

fn main() -> std::process::ExitCode {
    let _graphics = paint::Graphics::start();
    match options(std::env::args_os().skip(1)) {
        Ok(Some(opts)) => match shell::run(opts) {
            Ok(()) => std::process::ExitCode::SUCCESS,
            Err(error) => {
                shell::report_error(&error);
                std::process::ExitCode::FAILURE
            }
        },
        Ok(None) => {
            shell::attach_console();
            println!("{HELP}");
            std::process::ExitCode::SUCCESS
        }
        Err(error) => {
            shell::report_error(&format!("{error}\n{HELP}"));
            std::process::ExitCode::from(2)
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn parse(values: &[&str]) -> Result<Options, String> {
        options(values.iter().map(OsString::from)).map(|value| value.unwrap())
    }

    #[test]
    fn cli_requires_explicit_real_data_source() {
        assert!(matches!(parse(&[]).unwrap().source, Source::Demo));
        assert!(matches!(
            parse(&["--attach"]).unwrap().source,
            Source::Follow
        ));
        assert!(matches!(
            parse(&["--attach", "--demo"]).unwrap().source,
            Source::Demo
        ));
        assert!(matches!(
            parse(&["--attach", "--local"]).unwrap().source,
            Source::Local
        ));
        assert!(parse(&["--file"]).is_err());
        assert!(parse(&["--local", "--demo"]).is_err());
    }
}
