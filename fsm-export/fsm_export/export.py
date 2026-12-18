"""Оркестрация: инспекции → поиск Equipment → batch-операции → сухой прогон/отправка."""
from __future__ import annotations

from . import mapping
from .fsm_client import FsmClient


def run(inspections: list[dict], client: FsmClient, log=print) -> dict:
    result = {"inspections": len(inspections), "unmatched": [], "batches": [], "sent": []}

    for insp in inspections:
        tag = insp.get("pumpTag", "")
        eq = None
        try:
            eq = client.find_equipment(tag)  # в сухом прогоне всегда None
        except Exception as e:  # поиск не должен ронять сборку payload'ов
            log(f"[{tag}] поиск Equipment не удался: {e}")
        eq_id = (eq or {}).get("id")
        if not eq_id and not client.dry_run:
            result["unmatched"].append(tag)
            log(f"[{tag}] не найден Equipment по {client.cfg['equipment_match_field']} — пропуск")
            continue

        actions = mapping.build_actions(insp, client.cfg, eq_id)
        defects = mapping.detect_defects(insp.get("measurements", {}))
        log(f"[{tag}] дефектов: {len(defects)}; операций в batch: {len(actions)}"
            + ("" if eq_id else " (equipment не сопоставлен)"))
        result["batches"].append({"pumpTag": tag, "equipmentId": eq_id, "actions": actions})

    if client.dry_run:
        log("\n=== СУХОЙ ПРОГОН: ничего не отправлено. Итоговые payload'ы: ===")
        return result

    for b in result["batches"]:
        resp = client.batch(b["actions"])
        result["sent"].append({"pumpTag": b["pumpTag"], "response": resp})
        log(f"[{b['pumpTag']}] отправлено.")
    return result
