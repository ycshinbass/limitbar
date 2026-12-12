"""실제 로그인이나 요청 없이 잘못된 값·리셋·오래된 값의 오표시를 검사합니다."""
import time
import unittest
from quotas import claude_snapshot, codex_snapshot, gemini_snapshot, stale, selected, window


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


def gemini_usage(buckets, name="Gemini Models", status="SUCCESS", other=True):
    groups = [dict(name=name, buckets=buckets)]
    if other:
        groups.append(dict(name="Claude and GPT models", buckets=[
            dict(id="x", window="5h", remaining_fraction=1), dict(id="y", window="weekly", remaining_fraction=1)]))
    return dict(status=status, command=dict(name="usage", data=dict(groups=groups)))


class GeminiTests(unittest.TestCase):
    def test_actual_shape_rounds_down_and_ignores_other_group(self):
        sample = gemini_snapshot(gemini_usage([
            dict(id="a", window="weekly", remaining_fraction=0.8673271536827087, reset_time="2026-12-13T00:57:30Z"),
            dict(id="b", window="5h", remaining_fraction=0.8758355379104614, reset_time="2026-12-12T01:41:17Z")]), 100)
        self.assertEqual(sample["short"]["remaining"], 87)
        self.assertEqual(sample["short"]["minutes"], 300)
        self.assertEqual(sample["weekly"]["remaining"], 86)
        self.assertEqual(sample["weekly"]["resetsAt"], 1797123450)
        self.assertNotIn("id", sample["short"])

    def test_full_without_reset_and_float_edges(self):
        sample = gemini_snapshot(gemini_usage([dict(window="5h", remaining_fraction=1),
                                               dict(window="weekly", remaining_fraction=0.29, reset_time="")]))
        self.assertEqual(sample["short"]["remaining"], 100)
        self.assertIsNone(sample["short"]["resetsAt"])
        self.assertEqual(sample["weekly"]["remaining"], 29)
        zero = gemini_snapshot(gemini_usage([dict(window="5h", remaining_fraction=0)]))
        self.assertEqual(zero["short"]["remaining"], 0)
        self.assertIsNone(zero["weekly"])

    def test_invalid_values_are_rejected(self):
        for value in (None, True, "0.5", -0.01, 1.01, float("nan"), float("inf")):
            with self.subTest(value=value), self.assertRaises((ValueError, TypeError)):
                gemini_snapshot(gemini_usage([dict(window="5h", remaining_fraction=value)]))

    def test_missing_or_changed_shape_is_not_full(self):
        cases = [
            gemini_usage([]),
            gemini_usage([dict(window="daily", remaining_fraction=1)]),
            gemini_usage([dict(window="5h", remaining_fraction=1)], status="ERROR"),
            gemini_usage([dict(window="5h", remaining_fraction=1)], name="Other models"),
            gemini_usage([dict(window="5h", remaining_fraction=1), dict(window="5h", remaining_fraction=.5)]),
            dict(status="SUCCESS", command=dict(data=dict(groups=[
                dict(name="Gemini Models", buckets=[dict(window="5h", remaining_fraction=1)]),
                dict(name="Gemini Pro", buckets=[dict(window="5h", remaining_fraction=1)])]))),
        ]
        for usage in cases:
            with self.subTest(usage=usage), self.assertRaises(ValueError):
                gemini_snapshot(usage)
        for usage in (dict(status="SUCCESS"), dict(status="SUCCESS", command=dict(data={}))):
            with self.subTest(usage=usage), self.assertRaises((KeyError, TypeError, ValueError)):
                gemini_snapshot(usage)

    def test_past_reset_is_stale(self):
        sample = gemini_snapshot(gemini_usage([dict(window="5h", remaining_fraction=.5,
                                                    reset_time="2020-01-01T00:00:00Z")]), time.time())
        self.assertTrue(stale(sample))


if __name__ == "__main__":
    unittest.main()
