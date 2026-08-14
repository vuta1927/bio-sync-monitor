"""Consecutive scrape-failure counter driving monitor_scrape_failed.

In-memory, but seeded from trailing poll_runs at startup so a restart-loop
doesn't silently reset the count each boot.
"""

from datetime import datetime

from app.rules.condition import Condition, make_key

RULE_NAME = "monitor_scrape_failed"
CLUSTER_LABEL = "cluster"


class ScrapeFailureTracker:
    def __init__(self, consecutive: int = 0):
        self.consecutive = consecutive

    def record_failure(self) -> None:
        self.consecutive += 1

    def record_success(self) -> None:
        self.consecutive = 0

    def evaluate(
        self, threshold: int, observed_at: datetime, last_error: str | None
    ) -> list[Condition]:
        if self.consecutive < threshold:
            return []
        return [
            Condition(
                dedup_key=make_key(RULE_NAME, CLUSTER_LABEL, CLUSTER_LABEL),
                rule=RULE_NAME,
                severity="critical",
                vhost=CLUSTER_LABEL,
                queue=CLUSTER_LABEL,
                labels={"rule": RULE_NAME},
                annotations={
                    "consecutive": self.consecutive,
                    "last_error": (last_error or "")[:500],
                },
                observed_at=observed_at,
            )
        ]
