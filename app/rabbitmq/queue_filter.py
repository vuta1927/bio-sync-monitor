"""Pure queue selection: include/exclude globs (or exact names) + DLQ flagging.

Reused verbatim by the Config screen's "matched queues preview" (phase 05) —
a second matching implementation would drift and lie to the operator.
"""

from dataclasses import dataclass, replace
from fnmatch import fnmatchcase

from app.config.runtime_model import RuntimeConfig
from app.rabbitmq.queue_sample import QueueSample


@dataclass(frozen=True)
class FilterResult:
    selected: list[QueueSample]
    excluded_count: int


def _matches_any(name: str, globs: list[str]) -> bool:
    return any(fnmatchcase(name, pattern) for pattern in globs)


def select(samples: list[QueueSample], cfg: RuntimeConfig) -> FilterResult:
    """auto_discover=True → glob include minus glob exclude;
    auto_discover=False → include_patterns are exact names, no globbing."""
    selected: list[QueueSample] = []
    excluded = 0
    for sample in samples:
        if cfg.auto_discover:
            keep = _matches_any(sample.name, cfg.include_patterns) and not _matches_any(
                sample.name, cfg.exclude_patterns
            )
        else:
            keep = sample.name in cfg.include_patterns
        if not keep:
            excluded += 1
            continue
        selected.append(replace(sample, is_dlq=_matches_any(sample.name, cfg.dlq_patterns)))
    return FilterResult(selected=selected, excluded_count=excluded)
