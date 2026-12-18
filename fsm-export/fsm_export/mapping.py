"""Инспекция Goplant → объекты FSM (Equipment/ServiceCall/Activity/UDF/Attachment).

Пороги дефектов держим теми же, что в мониторе (report.py), чтобы Goplant и FSM
показывали одно и то же. Имена/коды полей DTO вынесены сюда в одно место —
на реальном тенанте их, возможно, придётся уточнить.
"""
from __future__ import annotations

import uuid


def new_id() -> str:
    return str(uuid.uuid4()).upper()


def _num(v):
    try:
        return float(str(v).replace(",", "."))
    except (TypeError, ValueError):
        return None


def detect_defects(m: dict) -> list[str]:
    """Список дефектов по порогам монитора. Пусто — насос в норме."""
    d = []
    nde_ge, de_ge = _num(m.get("nde_bearing_accel_ge")), _num(m.get("de_bearing_accel_ge"))
    if (nde_ge is not None and nde_ge > 4) or (de_ge is not None and de_ge > 4):
        d.append("Check bearing assembly vibration")
    for side, key in (("NDE", "nde_bearing_temp_c"), ("DE", "de_bearing_temp_c")):
        t = _num(m.get(key))
        if t is not None and t > 90:
            d.append(f"{side} bearing temperature high (>90°C): {t:g}")
        elif t is not None and t > 80:
            d.append(f"{side} bearing temperature elevated (>80°C): {t:g}")
    prs, prw = _num(m.get("slurry_pressure")), _num(m.get("gland_water_pressure"))
    if prs is not None and prw is not None:
        if prs >= prw - 0.35:
            d.append("Increase gland seal water pressure")
        elif prs <= prw - 2:
            d.append("Decrease gland seal water pressure")
    gland = (m.get("gland_seal") or "").strip()
    if gland == "High leakage":
        d.append("Adjust gland seal")
    elif gland == "Low leakage":
        d.append("Low water leakage, untorque packing")
    elif gland == "Change packing":
        d.append("Change packing")
    if (m.get("labyrinth") or "").strip() == "Add":
        d.append("Add grease to labyrinth sealings")
    belts = (m.get("belts") or "").strip()
    if belts == "Check tension":
        d.append("Check belts tension")
    elif belts == "Check pulley":
        d.append("Check pulleys condition")
    elif belts == "Change belts":
        d.append("Replace belts")
    if (m.get("performance") or "").strip() == "Alarm":
        d.append("Performance: Alarm")
    return d


def priority(defects: list[str], m: dict) -> str:
    if (m.get("performance") or "").strip() == "Alarm":
        return "HIGH"
    for key in ("nde_bearing_temp_c", "de_bearing_temp_c"):
        t = _num(m.get(key))
        if t is not None and t > 90:
            return "HIGH"
    return "MEDIUM" if defects else "LOW"


def _measurements_text(m: dict) -> str:
    labels = {
        "nde_bearing_rms_mm_s": "NDE вибрация RMS, мм/с",
        "nde_bearing_accel_ge": "NDE вибрация, gE",
        "de_bearing_rms_mm_s": "DE вибрация RMS, мм/с",
        "de_bearing_accel_ge": "DE вибрация, gE",
        "nde_bearing_temp_c": "NDE темп., °C",
        "de_bearing_temp_c": "DE темп., °C",
        "slurry_pressure": "Давление шлама",
        "gland_water_pressure": "Давление GSW",
        "flow": "Расход",
        "gland_seal": "Сальник",
        "labyrinth": "Лабиринт",
        "belts": "Ремни",
        "performance": "Состояние",
    }
    parts = []
    for k, lab in labels.items():
        v = m.get(k)
        if v not in (None, ""):
            parts.append(f"{lab}: {v}")
    return "; ".join(parts)


def _udf_values(cfg: dict, operating_hours) -> list[dict]:
    """UDF для наработки (моточасы). name — из конфига; meta.id уточним на тенанте."""
    out = []
    if operating_hours not in (None, ""):
        out.append({"name": cfg["udf"]["operating_hours"], "value": str(operating_hours)})
    return out


def build_actions(inspection: dict, cfg: dict, equipment_id: str | None) -> list[dict]:
    """Собрать batch-операции для одной инспекции: ServiceCall + Activity (+ Attachment)."""
    m = inspection.get("measurements", {})
    defects = detect_defects(m)
    sc_id, act_id = new_id(), new_id()
    tag = inspection.get("pumpTag", "")
    when = inspection.get("measureTime", "")
    dflt = cfg["defaults"]

    summary = "; ".join(defects) if defects else "Без замечаний"
    subject = f"Инспекция {tag} — {summary}"[:255]
    remarks = "\n".join(filter(None, [
        f"Насос: {tag}",
        f"Замер: {when}",
        f"Наработка, ч: {inspection.get('operatingHours')}" if inspection.get("operatingHours") not in (None, "") else "",
        f"Дефекты: {summary}",
        f"Замеры: {_measurements_text(m)}",
        f"Комментарий: {inspection.get('comments')}" if inspection.get("comments") else "",
    ]))

    service_call = {
        "id": sc_id,
        "subject": subject,
        "priority": priority(defects, m),
        "startDateTime": when or None,
        "remarks": remarks,
        "udfValues": _udf_values(cfg, inspection.get("operatingHours")),
    }
    for k, dk in (("type", "serviceCall_type"), ("status", "serviceCall_status"),
                  ("problemTypeCode", "problemTypeCode"), ("businessPartner", "businessPartner")):
        if dflt.get(dk):
            service_call[k] = dflt[dk]

    activity = {
        "id": act_id,
        "subject": subject,
        "startDateTime": when or None,
        "remarks": remarks,
        "object": {"objectId": sc_id, "objectType": "SERVICECALL"},
        "udfValues": _udf_values(cfg, inspection.get("operatingHours")),
    }
    if equipment_id:
        activity["equipment"] = equipment_id
    if dflt.get("businessPartner"):
        activity["businessPartner"] = dflt["businessPartner"]

    actions = [
        {"type": "CREATE", "dtoName": "ServiceCall", "dtoData": service_call},
        {"type": "CREATE", "dtoName": "Activity", "dtoData": activity},
    ]

    for photo in inspection.get("photos") or []:
        att = {
            "id": new_id(),
            "title": photo.get("title") or photo.get("fileName"),
            "fileName": photo.get("fileName"),
            "objectId": act_id,
            "objectType": "ACTIVITY",
            "_binaryPath": photo.get("path") or "",  # служебное: путь к файлу для заливки
        }
        actions.append({"type": "CREATE", "dtoName": "Attachment", "dtoData": att})

    return actions
