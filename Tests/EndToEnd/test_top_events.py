import json
import os
import re
import subprocess
import time
import unittest

import test_microservices as microservices


@unittest.skipUnless(os.environ.get("TEST_TOP_EVENTS") == "1", "requires an isolated Compose stack")
class TopEventsTests(microservices.MicroservicesTestCase):
    key = "events:top10"
    ttl = int(os.environ.get("TEST_TOP_EVENTS_TTL_SECONDS", "60"))

    @staticmethod
    def sql(query):
        return microservices.compose(
            "exec", "-T", "events-db", "psql", "-U", "postgres", "-d", "events", "-v", "ON_ERROR_STOP=1",
            "-Atc", query,
        )

    @staticmethod
    def redis(*args):
        return microservices.compose("exec", "-T", "redis", "redis-cli", "--raw", *args)

    @staticmethod
    def event_id(number):
        return f"00000000-0000-0000-0000-{number:012d}"

    def setUp(self):
        project = os.environ.get("COMPOSE_PROJECT_NAME", "")
        self.assertRegex(project, r"^practicum-sprint10-topcheck(?:-[a-z0-9]+)?$")
        self.assertEqual(self.sql("SELECT count(*) FROM events"), "0", "Top suite requires an empty Events database")
        self.assertEqual(self.redis("EXISTS", self.key), "0")
        self.sql("CREATE EXTENSION IF NOT EXISTS pg_stat_statements")
        self.addCleanup(self.redis, "DEL", self.key, f"event:{self.event_id(2)}")

    def get_top(self):
        return self.request("events", "GET", "/events/top", 200)

    def assert_ranking(self, items, numbers):
        self.assertEqual([item["id"] for item in items], [self.event_id(number) for number in numbers])

    def seed_events(self):
        fixtures = (
            (1, "Finished 80 percent", 10, 2, False),
            (2, "Upcoming 80 percent", 100, 20, False),
            (3, "Most bookings, 70 percent", 1000, 300, False),
            (4, "Near half, lower", 2147483645, 1073741823, False),
            (5, "Near half, higher", 2147483647, 1073741824, False),
            *[(number, f"Fixture {number}", 100, 70 + number, False) for number in range(6, 14)],
            (14, "Invalid zero capacity", 0, 0, False),
            (15, "Deleted and full", 10, 0, True),
        )
        values = []
        ids = []
        for number, title, total, available, deleted in fixtures:
            event_id = self.event_id(number)
            ids.append(f"'{event_id}'")
            start, end = (-2, -1) if number == 1 else (1, 2)
            values.append(
                f"('{event_id}', '{event_id}', '{title}', now() + interval '{start} day', "
                f"now() + interval '{end} day', {total}, {available}, {str(deleted).lower()})"
            )
        self.addCleanup(self.sql, f"DELETE FROM events WHERE id IN ({', '.join(ids)})")
        self.sql(
            "INSERT INTO events (id, version, title, start_at, end_at, total_seats, available_seats, is_deleted) VALUES "
            + ", ".join(values)
        )

    def ranking_stats(self):
        statements = json.loads(self.sql(
            "SELECT COALESCE(json_agg(json_build_object('query', query, 'calls', calls, 'rows', rows)), '[]') "
            "FROM pg_stat_statements WHERE dbid = (SELECT oid FROM pg_database WHERE datname = current_database())"
        ))
        ranked = []
        for item in statements:
            query = " ".join(item["query"].replace('"', "").lower().split())
            order_by = re.search(r"\border\s+by\s+(.+?)\s+limit\b", query)
            if (query.startswith("select ") and re.search(r"\bfrom\s+(?:\w+\.)?events\b", query)
                    and order_by and "available_seats" in order_by[1]):
                ranked.append((item, order_by[1]))
        self.assertEqual(len(ranked), 1, f"Expected one server-side ranking statement: {ranked}")
        matching, order_by = ranked[0]
        self.assertRegex(order_by, r"\bavailable_seats\b.*?/.*?\btotal_seats\b.*?\bdesc\s*,\s*(?:\w+\.)?id\b")
        return matching["calls"], matching["rows"]

    @staticmethod
    def events_process():
        container = microservices.compose("ps", "-q", "events")
        return subprocess.run(
            ["docker", "inspect", "--format", "{{.Id}} {{.State.StartedAt}}", container],
            check=True, capture_output=True, text=True, timeout=10,
        ).stdout.strip()

    def test_public_top_ranking_cache_ttl_fallback_and_recovery(self):
        self.assertEqual(self.get_top(), [])
        self.assertEqual(json.loads(self.redis("GET", self.key)), [])
        baseline_calls, baseline_rows = self.ranking_stats()

        paths = self.request("events", "GET", "/openapi/v1.json", 200)["paths"]
        top_operation = paths["/events/top"]["get"]
        self.assertFalse(top_operation.get("security"))
        self.assertIn("200", top_operation["responses"])
        self.assertIn("200", paths["/events/{id}"]["get"]["responses"])

        self.seed_events()
        self.assertEqual(self.get_top(), [])
        self.assertEqual(self.ranking_stats(), (baseline_calls, baseline_rows))
        # Удаляем только созданный тестом пустой результат перед проверкой заполненной выборки.
        self.redis("DEL", self.key)

        initial_order = (1, 2, 3, 5, 4, 6, 7, 8, 9, 10)
        miss = self.get_top()
        self.assert_ranking(miss, initial_order)
        pttl = int(self.redis("PTTL", self.key))
        self.assertGreater(pttl, (self.ttl - 4) * 1000)
        self.assertLessEqual(pttl, self.ttl * 1000)
        self.assertEqual(json.loads(self.redis("GET", self.key)), miss)
        after_miss = (baseline_calls + 1, baseline_rows + 10)
        self.assertEqual(self.ranking_stats(), after_miss)

        card_id = self.event_id(2)
        card = self.request("events", "GET", f"/events/{card_id}", 200)
        self.assertEqual(card["id"], card_id)
        self.assertEqual(card["totalSeats"], 100)
        self.assertEqual(set(card), set(miss[0]))

        promoted = self.event_id(13)
        self.sql(f"UPDATE events SET available_seats = 0 WHERE id = '{promoted}'")
        microservices.compose("pause", "events-db")
        try:
            self.assert_ranking(self.get_top(), initial_order)
        finally:
            microservices.compose("unpause", "events-db")
        after_hit = int(self.redis("PTTL", self.key))
        self.assertGreater(after_hit, 0)
        self.assertLess(after_hit, pttl)
        self.assertEqual(self.ranking_stats(), after_miss)

        deadline = time.monotonic() + self.ttl + 10
        while self.redis("EXISTS", self.key) == "1":
            self.assertLess(time.monotonic(), deadline, "top key did not naturally expire")
            time.sleep(0.5)
        updated_order = (13, 1, 2, 3, 5, 4, 6, 7, 8, 9)
        self.assert_ranking(self.get_top(), updated_order)
        self.assertEqual(self.ranking_stats(), (after_miss[0] + 1, after_miss[1] + 10))

        # Ключ должен заполниться заново, а не восстановиться из снимка Redis.
        self.redis("DEL", self.key)
        process = self.events_process()
        try:
            microservices.compose("stop", "-t", "3", "redis")
            self.assert_ranking(self.get_top(), updated_order)
        finally:
            microservices.compose("start", "--wait", "--wait-timeout", "30", "redis", timeout=45)

        def recovered():
            items = self.get_top()
            return items if self.redis("EXISTS", self.key) == "1" else None

        self.assert_ranking(self.wait_until(recovered, "top cache did not recover"), updated_order)
        self.assertEqual(self.events_process(), process)


if __name__ == "__main__":
    unittest.main(verbosity=2)
