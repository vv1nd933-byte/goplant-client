"""Запуск выгрузки из командной строки. По умолчанию — сухой прогон.

Примеры:
  python -m fsm_export.cli --input samples/goplant_report.sample.json --dry-run
  python -m fsm_export.cli --input report.json --config config.json --send --token "BEARER..."
"""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

from . import config as cfgmod
from .export import run
from .fsm_client import FsmClient, FsmError


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description="Выгрузка отчётов инспекций Goplant в SAP FSM")
    ap.add_argument("--input", required=True, help="JSON-массив инспекций")
    ap.add_argument("--config", help="config.json (кластер, account, company, версии DTO)")
    mode = ap.add_mutually_exclusive_group()
    mode.add_argument("--dry-run", action="store_true", help="по умолчанию: ничего не отправлять")
    mode.add_argument("--send", action="store_true", help="боевой режим: отправить в FSM")
    ap.add_argument("--token", help="bearer-токен из интерактивного входа FSM (вариант A, только в памяти)")
    ap.add_argument("--out", help="файл для сохранения итогового JSON (payload'ы/ответы)")
    args = ap.parse_args(argv)

    dry = not args.send
    cfg = cfgmod.load(args.config)
    inspections = json.loads(Path(args.input).read_text(encoding="utf-8"))
    if isinstance(inspections, dict):
        inspections = [inspections]

    client = FsmClient(cfg, token=args.token, dry_run=dry)
    if not dry and not args.token:
        # вариант B: попробовать password-грант, если токен не вставлен
        try:
            client.login_password_grant()
        except FsmError as e:
            print("Ошибка авторизации:", e, file=sys.stderr)
            print("Передайте --token (вариант A) или заполните oauth в конфиге (вариант B).", file=sys.stderr)
            return 2

    try:
        result = run(inspections, client)
    except FsmError as e:
        print("Ошибка FSM:", e, file=sys.stderr)
        return 1

    text = json.dumps(result, ensure_ascii=False, indent=2)
    if args.out:
        Path(args.out).write_text(text, encoding="utf-8")
        print(f"\nРезультат сохранён: {args.out}")
    else:
        print(text)
    if result.get("unmatched"):
        print("\nНе сопоставлены с Equipment:", ", ".join(result["unmatched"]), file=sys.stderr)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
