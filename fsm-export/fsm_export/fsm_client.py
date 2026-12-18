"""Клиент SAP FSM Data API.

ВАЖНО / НЕОФИЦИАЛЬНЫЙ ПУТЬ: получение токена через интерактивный вход
пользователя (вставка bearer-токена) или через password-грант с чужим
client_id — временный обход в отсутствие зарегистрированного OAuth-клиента и
согласования с ИБ. Токен держится ТОЛЬКО В ПАМЯТИ на время операции и нигде не
сохраняется. Правильный вариант — зарегистрированный у админов FSM OAuth-клиент
(grant_type=client_credentials). Переход на него — только смена конфига.
"""
from __future__ import annotations

import base64
import os
from typing import Any


class FsmError(Exception):
    pass


class FsmClient:
    def __init__(self, cfg: dict, token: str | None = None, dry_run: bool = True):
        self.cfg = cfg
        self.dry_run = dry_run
        self._token = (token or "").strip()
        self.base = cfg["cluster_url"].rstrip("/")
        self.sent: list[dict] = []  # что реально ушло (для отчёта)

    # ---- общие параметры/заголовки ----------------------------------------
    def _common_params(self, dtos: str) -> dict:
        return {"account": self.cfg["account"], "company": self.cfg["company"], "dtos": dtos}

    def _headers(self) -> dict:
        if not self._token:
            raise FsmError("Нет токена FSM. Передайте --token (вариант A) или настройте oauth (вариант B).")
        return {
            "Authorization": "bearer " + self._token,
            "Content-Type": "application/json",
            "X-Client-ID": self.cfg["client_header_id"],
            "X-Client-Version": self.cfg["client_header_version"],
        }

    def dto_tag(self, name: str) -> str:
        ver = self.cfg["dto_versions"].get(name)
        return f"{name}.{ver}" if ver is not None else name

    # ---- авторизация -------------------------------------------------------
    def login_password_grant(self) -> None:
        """Вариант B: получить токен по логину/паролю пользователя FSM.

        Требует client_id/secret (чужой «публичный» — неофициально) и учётку.
        Не работает из браузера (CORS). Только для боевого режима.
        """
        oauth = self.cfg.get("oauth", {})
        pwd = os.environ.get(oauth.get("password_env", "FSM_PASSWORD"), "")
        if not (oauth.get("client_id") and oauth.get("username") and pwd):
            raise FsmError("Для password-гранта нужны oauth.client_id, oauth.username и пароль в env "
                           f"{oauth.get('password_env', 'FSM_PASSWORD')}.")
        import requests  # ленивый импорт: сухой прогон не требует requests

        basic = base64.b64encode(f"{oauth['client_id']}:{oauth.get('client_secret','')}".encode()).decode()
        r = requests.post(
            f"{self.base}/api/oauth2/v2/token",
            headers={"Authorization": "Basic " + basic,
                     "Content-Type": "application/x-www-form-urlencoded;charset=UTF-8"},
            data={"grant_type": "password", "username": oauth["username"], "password": pwd},
            timeout=60,
        )
        if not r.ok:
            raise FsmError(f"OAuth {r.status_code}: {r.text[:300]}")
        tok = r.json().get("access_token")
        if not tok:
            raise FsmError(f"В ответе OAuth нет access_token: {r.text[:300]}")
        self._token = tok  # только в памяти

    def set_token(self, token: str) -> None:
        self._token = (token or "").strip()

    # ---- чтение (Query API) -----------------------------------------------
    def query(self, coresql: str, dtos: list[str]) -> list[dict]:
        if self.dry_run:
            return []
        import requests

        params = self._common_params(",".join(self.dto_tag(d) for d in dtos))
        params["query"] = coresql
        r = requests.get(f"{self.base}/api/query/v1", headers=self._headers(), params=params, timeout=120)
        if not r.ok:
            raise FsmError(f"Query {r.status_code}: {r.text[:300]}")
        return r.json().get("data", [])

    def find_equipment(self, tag: str) -> dict | None:
        field = self.cfg["equipment_match_field"]
        value = (self.cfg.get("equipment_tag_prefix", "") or "") + tag
        rows = self.query(
            f"SELECT eq FROM Equipment eq WHERE eq.{field} = '{value}'", ["Equipment"]
        )
        for row in rows:
            eq = row.get("equipment") or row.get("Equipment") or row
            if eq:
                return eq
        return None

    # ---- запись (batch) ----------------------------------------------------
    def batch(self, actions: list[dict]) -> Any:
        """actions: [{type:'CREATE', dtoName, dtoData}, ...] в порядке массива."""
        body = {"actions": actions}
        if self.dry_run:
            return {"dryRun": True, "actions": actions}
        import requests

        params = self._common_params(",".join(
            sorted({self.dto_tag(a["dtoName"]) for a in actions})))
        r = requests.post(f"{self.base}/api/data/v4/actions",
                          headers=self._headers(), params=params, json=body, timeout=180)
        if not r.ok:
            raise FsmError(f"Batch {r.status_code}: {r.text[:500]}")
        self.sent.append(body)
        return r.json()
