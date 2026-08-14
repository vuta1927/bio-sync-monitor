"""Per-queue rule override resolution with deterministic precedence.

Precedence (highest first): exact-name pattern > longer glob > rule-specific
override > all-rules override > lowest id. Overlapping overrides (e.g. `ops.*`
and `ops.heartbeat` both matching `ops.heartbeat`) must resolve identically
regardless of DB row order — that's what the precomputed sort key guarantees.
"""

from dataclasses import dataclass
from fnmatch import fnmatchcase

from app.rules.condition import RuleParams

_GLOB_CHARS = set("*?[")


def _is_exact(pattern: str) -> bool:
    return not any(char in _GLOB_CHARS for char in pattern)


@dataclass(frozen=True)
class _Entry:
    id: int
    vhost: str | None
    queue_pattern: str
    rule: str | None
    alerts_enabled: bool
    params: dict
    sort_key: tuple


class Resolver:
    def __init__(self, entries: list[_Entry]):
        self._entries = entries  # pre-sorted by precedence, most specific first

    @classmethod
    def build(cls, overrides: list[dict]) -> "Resolver":
        entries = [
            _Entry(
                id=row["id"],
                vhost=row.get("vhost"),
                queue_pattern=row["queue_pattern"],
                rule=row.get("rule"),
                alerts_enabled=row["alerts_enabled"],
                params=row.get("params") or {},
                sort_key=(
                    not _is_exact(row["queue_pattern"]),  # exact (False) sorts first
                    -len(row["queue_pattern"]),            # longer glob sorts first
                    row.get("rule") is None,               # rule-specific (False) sorts first
                    row["id"],                             # deterministic tie-break
                ),
            )
            for row in overrides
        ]
        entries.sort(key=lambda entry: entry.sort_key)
        return cls(entries)

    def params_for(
        self, vhost: str, queue: str, rule: str, global_thresholds: dict
    ) -> RuleParams | None:
        """None ⇒ alerts disabled for this queue/rule; no condition should be emitted."""
        for entry in self._entries:
            if entry.vhost is not None and entry.vhost != vhost:
                continue
            if entry.rule is not None and entry.rule != rule:
                continue
            if not fnmatchcase(queue, entry.queue_pattern):
                continue
            if not entry.alerts_enabled:
                return None
            merged = {**global_thresholds, **entry.params}
            return RuleParams(enabled=True, thresholds=merged, override_applied=True)
        return RuleParams(enabled=True, thresholds=global_thresholds, override_applied=False)
