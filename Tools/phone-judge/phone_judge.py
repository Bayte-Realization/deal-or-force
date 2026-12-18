"""Offline subset of work/phone-judge (4ef650c9). Reads previously recorded measurements."""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

from judge import gates, report

EXIT = {gates.PASS: 0, gates.FAIL: 1, gates.INCONCLUSIVE: 2}


def main(argv: list[str] | None = None) -> int:
    cli = argparse.ArgumentParser(description="Анализ сохранённых замеров Android без подключения к устройству")
    commands = cli.add_subparsers(dest="command", required=True)
    parse = commands.add_parser("parse", help="построить отчёт по замерам")
    parse.add_argument("capture", type=Path)
    parse.add_argument("--out", type=Path, help="новая папка для report.json и report.md")
    compare = commands.add_parser("compare", help="сравнить два отчёта")
    compare.add_argument("before", type=Path)
    compare.add_argument("after", type=Path)
    for sub in (commands.add_parser("gates", help="показать пороги"), parse):
        sub.add_argument("--gates", type=Path, help="файл порогов JSON")
    args = cli.parse_args(argv)
    try:
        if args.command == "compare":
            before, after = [json.loads(p.read_bytes()) for p in (args.before, args.after)]
            summary, code = report.compare(before, after)
            print(summary)
            return code
        limits = gates.load(args.gates)
        if args.command == "gates":
            print(gates.describe(limits))
            return 0
        result = report.compute(args.capture, limits)
        if args.out:
            args.out.mkdir(exist_ok=False, parents=True)
            report.write(args.out, result)
            print(result["verdict"], args.out)
        else:
            print(report.markdown(result))
        return EXIT[result["verdict"]]
    except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
        print(f"Не удалось обработать данные. {error}", file=sys.stderr)
        return 3


if __name__ == "__main__":
    sys.exit(main())
