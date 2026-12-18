"""Конфиг подключения к FSM. Токен здесь не хранится — он только в памяти."""
from __future__ import annotations

import json
from pathlib import Path

DEFAULTS = {
    "cluster_url": "https://eu.fsm.cloud.sap",
    "account": "",
    "company": "",
    "client_header_id": "goplant-fsm-export",
    "client_header_version": "0.1",
    "dto_versions": {
        "Equipment": 24,
        "ServiceCall": 25,
        "Activity": 28,
        "Attachment": 16,
        "UdfValue": 11,
    },
    "equipment_match_field": "externalId",
    "equipment_tag_prefix": "",
    "udf": {"operating_hours": "GOPLANT_OPERATING_HOURS"},
    "defaults": {
        "serviceCall_type": "",
        "serviceCall_status": "",
        "problemTypeCode": "",
        "businessPartner": "",
    },
    "oauth": {
        "grant_type": "password",
        "client_id": "",
        "client_secret": "",
        "username": "",
        "password_env": "FSM_PASSWORD",
    },
}


def _deep_update(base: dict, over: dict) -> dict:
    out = dict(base)
    for k, v in over.items():
        if isinstance(v, dict) and isinstance(out.get(k), dict):
            out[k] = _deep_update(out[k], v)
        else:
            out[k] = v
    return out


def load(path: str | None) -> dict:
    cfg = json.loads(json.dumps(DEFAULTS))  # глубокая копия
    if path:
        data = json.loads(Path(path).read_text(encoding="utf-8"))
        data.pop("_comment", None)
        if isinstance(data.get("oauth"), dict):
            data["oauth"].pop("_comment", None)
        cfg = _deep_update(cfg, data)
    return cfg
