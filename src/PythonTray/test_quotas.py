"""실제 로그인이나 요청 없이 잘못된 값·리셋·오래된 값의 오표시를 검사합니다."""
import time
import unittest
from quotas import claude_snapshot, codex_snapshot, stale, selected, window


class QuotaTests(unittest.TestCase):
    def test_claude_official_and_cache_agree(self):
        reset = 2000000000
        a = claude_snapshot({"five_hour": dict(used_percentage=21, resets_at=reset)}, 100)
        b = claude_snapshot({"five_hour": dict(utilization=21, resets_at="2033-05-18T03:33:20+00:00")}, 100, True)
        self.assertEqual(a, b)
        self.assertEqual(a["short"]["remaining"], 79)
        self.assertIsNone(a["weekly"])

    def test_invalid_percentages_are_rejected(self):
        for value in (None, True, "20", -1, 101, float("nan"), float("inf")):
            with self.subTest(value=value), self.assertRaises((ValueError, TypeError)):
                window(value, 300)

    def test_stale_and_reset(self):
        self.assertTrue(stale({"error": "offline"}))
        self.assertTrue(stale({}))
        sample = dict(fetchedAt=1000, short=dict(resetsAt=2000), weekly=None)
        self.assertFalse(stale(sample, 1100))
        self.assertTrue(stale(sample, 1700))
        self.assertTrue(stale(sample, 900))
        sample["fetchedAt"] = 1950
        self.assertTrue(stale(sample, 2000))

    def test_codex_weekly_only_is_not_invented(self):
        sample = codex_snapshot(dict(rateLimits=dict(primary=dict(usedPercent=47, windowDurationMins=10080))))
        self.assertIsNone(sample["short"])
        self.assertEqual(selected(sample)["remaining"], 53)
        with self.assertRaises(ValueError):
            codex_snapshot(dict(rateLimits=dict(limitId="other")))

    def test_missing_claude_is_unknown(self):
        with self.assertRaises(ValueError):
            claude_snapshot({}, time.time())


if __name__ == "__main__":
    unittest.main()
