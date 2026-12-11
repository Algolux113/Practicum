import json
import os
import unittest
from contextlib import contextmanager
from uuid import uuid4

import test_microservices as microservices


@unittest.skipUnless(os.environ.get("TEST_REDIS_WRITE_FAILURES") == "1", "requires an isolated Compose stack")
class RedisWriteFailureTests(microservices.MicroservicesTestCase):
    def setUp(self):
        project = os.environ.get("COMPOSE_PROJECT_NAME", "")
        self.assertRegex(project, r"^practicum-sprint10-redis-regression(?:-[a-z0-9]+)?$")
        self.assertRegex(self.redis("CONFIG", "GET", "min-replicas-to-write"), r"^min-replicas-to-write\n\d+$")

    @staticmethod
    def redis(*args):
        return microservices.compose("exec", "-T", "redis", "redis-cli", "--raw", *args)

    @staticmethod
    def sql(query):
        return microservices.compose(
            "exec", "-T", "events-db", "psql", "-U", "postgres", "-d", "events", "-v", "ON_ERROR_STOP=1",
            "-Atc", query,
        )

    @contextmanager
    def redis_refuses_writes(self):
        option = "min-replicas-to-write"
        original = self.redis("CONFIG", "GET", option).splitlines()[-1]
        try:
            self.assertEqual(self.redis("CONFIG", "SET", option, "1"), "OK")
            probe = f"test:noreplicas:{uuid4()}"
            self.assertRegex(self.redis("SET", probe, "1", "EX", "15"), r"^NOREPLICAS\b")
            yield
        finally:
            self.assertEqual(self.redis("CONFIG", "SET", option, original), "OK")

    def test_reads_and_mutations_survive_noreplicas(self):
        admin = self.login("Admin")
        paths = {purpose: self.create_event(admin, capacity=4) for purpose in ("miss", "update", "delete")}
        ids = {purpose: path.rsplit("/", 1)[-1] for purpose, path in paths.items()}
        keys = {purpose: f"event:{event_id}" for purpose, event_id in ids.items()}
        self.addCleanup(self.redis, "DEL", *keys.values(), "events:top10")
        cards = {purpose: self.request("events", "GET", paths[purpose], 200) for purpose in ("update", "delete")}
        self.assertEqual(self.redis("EXISTS", keys["update"], keys["delete"]), "2")
        self.redis("DEL", "events:top10")

        with self.redis_refuses_writes():
            for purpose, path in (("miss", paths["miss"]), ("top", "/events/top")):
                with self.subTest(read=purpose):
                    response = self.request("events", "GET", path, 200)
                    if purpose == "miss":
                        self.assertEqual(response["id"], ids["miss"])
                    else:
                        self.assertIsInstance(response, list)
                    cache_key = keys["miss"] if purpose == "miss" else "events:top10"
                    self.assertEqual(self.redis("EXISTS", cache_key), "0")

            with self.subTest(write="update"):
                title = "E2E updated with NOREPLICAS"
                self.update_card_title(paths["update"], admin, cards["update"], title)
                self.assertEqual(self.sql(f"SELECT title FROM events WHERE id = '{ids['update']}'"), title)

            with self.subTest(write="delete"):
                self.request("events", "DELETE", paths["delete"], 204, admin)
                self.assertEqual(self.sql(f"SELECT is_deleted FROM events WHERE id = '{ids['delete']}'"), "t")

        with self.subTest(recovery="writes"):
            self.request("events", "GET", paths["miss"], 200)
            self.request("events", "GET", "/events/top", 200)
            self.assertEqual(self.redis("EXISTS", keys["miss"], "events:top10"), "2")

    def test_kafka_advances_past_reserve_and_release_when_redis_refuses_writes(self):
        path = self.create_event(self.login("Admin"), capacity=4)
        owner = self.login("User")
        event_id = path.rsplit("/", 1)[-1]
        key = f"event:{event_id}"
        self.assertEqual(self.request("events", "GET", path, 200)["availableSeats"], 4)
        self.assertEqual(self.redis("EXISTS", key), "1")

        with self.redis_refuses_writes():
            booking = self.request("bookings", "POST", f"{path}/book", 202, owner)
            booking_path = f"/bookings/{booking['id']}"
            self.addCleanup(self.request, "bookings", "DELETE", booking_path, 204, owner)
            self.wait_until(
                lambda: self.request("bookings", "GET", booking_path, 200, owner)["status"] == "Confirmed",
                "Kafka did not confirm the reservation",
            )
            self.replay_and_wait("reserve", event_id, booking["id"])
            self.assertEqual(self.available_seats(event_id), 3)
            self.assertEqual(json.loads(self.redis("GET", key))["availableSeats"], 4)

            self.request("bookings", "DELETE", booking_path, 204, owner)
            self.wait_until(lambda: self.available_seats(event_id) == 4, "Kafka did not release the reserved seat")
            self.replay_and_wait("release", event_id, booking["id"])
            self.assertEqual(self.available_seats(event_id), 4)

        # Повтор успешно удаляет старый ключ после восстановления записи Redis.
        self.replay_and_wait("release", event_id, booking["id"])
        self.assertEqual(self.redis("EXISTS", key), "0")
        self.assertEqual(self.request("events", "GET", path, 200)["availableSeats"], 4)
        self.assertEqual(self.redis("EXISTS", key), "1")

    def available_seats(self, event_id):
        return int(self.sql(f"SELECT available_seats FROM events WHERE id = '{event_id}'"))

    def replay_and_wait(self, command, event_id, booking_id):
        marker_id = str(uuid4())
        self.addCleanup(self.sql, f"DELETE FROM booking_seat_reservations WHERE booking_id = '{marker_id}'")
        messages = (
            {"command": command, "bookingId": booking_id, "eventId": event_id},
            {"command": "release", "bookingId": marker_id, "eventId": event_id},
        )
        records = "".join(f"{event_id}|{json.dumps(message)}\n" for message in messages)
        microservices.compose(
            "exec", "-T", "kafka", "kafka-console-producer", "--bootstrap-server", "kafka:29092",
            "--topic", "booking-seat-commands", "--property", "parse.key=true", "--property", "key.separator=|",
            stdin=records,
        )
        self.wait_until(
            lambda: self.sql(f"SELECT count(*) FROM booking_seat_reservations WHERE booking_id = '{marker_id}' "
                             "AND cancelled") == "1",
            f"Kafka did not reach the record after replayed {command} in the same partition",
        )


if __name__ == "__main__":
    unittest.main(verbosity=2)
