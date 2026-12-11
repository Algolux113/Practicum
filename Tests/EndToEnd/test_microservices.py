import json
import os
import subprocess
import time
import unittest
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timedelta, timezone
from urllib.error import HTTPError
from urllib.parse import urlencode
from urllib.request import Request, urlopen
from uuid import uuid4


PORTS = {
    service: os.environ.get(f"{service.upper()}_PORT", port)
    for service, port in {"users": "5101", "events": "5102", "bookings": "5103"}.items()
}


def compose(*args, stdin=None, timeout=30):
    return subprocess.run(
        ["docker", "compose", *args],
        input=stdin,
        capture_output=True,
        text=True,
        check=True,
        timeout=timeout,
    ).stdout.strip()


class MicroservicesTestCase(unittest.TestCase):
    def request(
        self, service, method, path, expected, token=None, payload=None, idempotency_key=None,
        *, expect_auth_problem=False,
    ):
        headers = {}
        if idempotency_key is not None:
            headers["Idempotency-Key"] = idempotency_key
        if token:
            headers["Authorization"] = f"Bearer {token}"
        data = None
        if payload is not None:
            headers["Content-Type"] = "application/json"
            data = json.dumps(payload).encode()

        request = Request(
            f"http://127.0.0.1:{PORTS[service]}{path}",
            data=data,
            headers=headers,
            method=method,
        )
        try:
            response = urlopen(request, timeout=5)
        except HTTPError as error:
            response = error

        with response:
            body = response.read()
            statuses = expected if isinstance(expected, tuple) else (expected,)
            self.assertIn(response.status, statuses, f"{method} {path}: {body!r}")
            media_type = response.headers.get_content_type()
            if expect_auth_problem:
                self.assertEqual(media_type, "application/problem+json")
                problem = json.loads(body)
                self.assertEqual(problem["status"], response.status)
                self.assertEqual(problem["instance"], path)
                section = {401: "15.5.2", 403: "15.5.4"}[response.status]
                self.assertEqual(problem["type"], f"https://www.rfc-editor.org/rfc/rfc9110#section-{section}")
                self.assertTrue(problem["title"])
                self.assertTrue(problem["detail"])
                if response.status == 401:
                    self.assertEqual(response.headers.get_all("WWW-Authenticate"), ["Bearer"])
                else:
                    self.assertIsNone(response.headers.get("WWW-Authenticate"))
                return problem
            return json.loads(body) if media_type.endswith("json") and body else None

    def login(self, role):
        credentials = {"login": f"e2e-{uuid4().hex}", "password": uuid4().hex}
        self.request("users", "POST", "/auth/register", 204, payload={**credentials, "role": role})
        self.addCleanup(
            compose, "exec", "-T", "users-db", "psql", "-U", "postgres", "-d", "users",
            "-v", "ON_ERROR_STOP=1", "-c", f"DELETE FROM users WHERE login = '{credentials['login']}'",
        )
        return self.request("users", "POST", "/auth/login", 200, payload=credentials)["token"]

    def wait_until(self, condition, message):
        deadline = time.monotonic() + 35
        while time.monotonic() < deadline:
            if result := condition():
                return result
            time.sleep(0.5)
        self.fail(message)

    def create_event(self, admin, capacity):
        now = datetime.now(timezone.utc)
        event_id = self.request("events", "POST", "/events", 201, admin, {
            "title": f"E2E {uuid4().hex}",
            "startAt": (now + timedelta(days=1)).isoformat(),
            "endAt": (now + timedelta(days=2)).isoformat(),
            "totalSeats": capacity,
        })["id"]
        path = f"/events/{event_id}"
        self.addCleanup(self.delete_event_after_releases, path, admin)
        return path

    def delete_event_after_releases(self, path, admin):
        def deleted():
            result = self.request("events", "DELETE", path, (204, 404, 409), admin)
            return result is None or result["status"] == 404

        self.wait_until(deleted, f"Events did not release the seats before deleting {path}")

    def update_card_title(self, event_path, admin, card, title):
        data = {field: card[field] for field in ("description", "startAt", "endAt", "totalSeats")}
        self.request("events", "PUT", event_path, 204, admin, {**data, "title": title})


class MicroservicesTests(MicroservicesTestCase):
    def test_registration_rejects_overlong_login(self):
        error = self.request("users", "POST", "/auth/register", 400, payload={
            "login": "я" * 101,
            "password": uuid4().hex,
        })
        self.assertIn("100", error["detail"])

    def test_each_service_applies_its_own_migrations(self):
        expected = {
            "users": ({"users"}, ["InitialUsers"]),
            "events": ({"events", "processed_booking_confirmations", "booking_seat_reservations",
                        "booking_seat_result_outbox"},
                       ["InitialEvents", "AddProcessedBookingConfirmations", "AddBookingSeatReservations",
                        "UseSnakeCaseForBookingSeatColumns", "AddBookingCompletionResult"]),
            "bookings": ({"bookings", "booking_confirmation_outbox", "booking_seat_command_outbox"},
                         ["InitialBookings", "AddBookingConfirmationOutbox", "AddBookingSeatCommandOutbox",
                          "UseSnakeCaseForBookingSeatCommandColumns", "AddBookingReconciliation"]),
        }
        for service, (tables, migrations) in expected.items():
            with self.subTest(service=service):
                psql = ("exec", "-T", f"{service}-db", "psql", "-U", "postgres", "-d", service, "-Atc")
                actual = compose(*psql, "SELECT tablename FROM pg_tables WHERE schemaname = 'public'")
                self.assertEqual(set(actual.splitlines()), tables | {"__EFMigrationsHistory"})
                applied = compose(
                    *psql, 'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId"',
                )
                self.assertEqual([item.split("_", 1)[1] for item in applied.splitlines()], migrations)
                non_snake_case = compose(
                    *psql, "SELECT table_name || '.' || column_name FROM information_schema.columns "
                    "WHERE table_schema = 'public' AND table_name <> '__EFMigrationsHistory' "
                    "AND column_name !~ '^[a-z][a-z0-9_]*$'",
                )
                self.assertEqual(non_snake_case, "")

    def test_concurrent_requests_respect_active_booking_limit(self):
        event_path = self.create_event(self.login("Admin"), capacity=20)
        owner = self.login("User")

        def book(_):
            return self.request("bookings", "POST", f"{event_path}/book", (202, 409), owner)

        with ThreadPoolExecutor(max_workers=11) as pool:
            responses = list(pool.map(book, range(11)))

        booking_ids = [response["id"] for response in responses if "id" in response]
        for booking_id in booking_ids:
            self.addCleanup(self.request, "bookings", "DELETE", f"/bookings/{booking_id}", 204, owner)
        self.assertEqual(len(booking_ids), 10)
        self.assertEqual(len(set(booking_ids)), 10)
        self.assertEqual([response["status"] for response in responses if "id" not in response], [409])
        self.wait_until(
            lambda: self.request("events", "GET", event_path, 200)["availableSeats"] == 10,
            "Events did not apply all ten accepted bookings",
        )

    def test_concurrent_retries_with_same_key_create_one_booking(self):
        admin, owner = self.login("Admin"), self.login("User")
        first = self.create_event(admin, capacity=4)
        other = self.create_event(admin, capacity=4)
        key = uuid4().hex

        def book(_):
            return self.request("bookings", "POST", f"{first}/book", 202, owner, idempotency_key=key)["id"]

        with ThreadPoolExecutor(max_workers=4) as pool:
            ids = set(pool.map(book, range(4)))
        for booking_id in ids:
            self.addCleanup(self.request, "bookings", "DELETE", f"/bookings/{booking_id}", 204, owner)
        self.assertEqual(len(ids), 1)
        self.request("bookings", "POST", f"{other}/book", 409, owner, idempotency_key=key)
        self.wait_until(
            lambda: self.request("events", "GET", first, 200)["availableSeats"] == 3,
            "The idempotent request did not reserve exactly one seat",
        )

    def test_completed_event_frees_active_booking_limit(self):
        admin, owner = self.login("Admin"), self.login("User")
        historical = self.create_event(admin, capacity=10)
        future = self.create_event(admin, capacity=2)
        event_id = historical.rsplit("/", 1)[-1]

        # В изолированной тестовой базе очищаем историю, чтобы тест можно было повторять.
        self.addCleanup(
            compose, "exec", "-T", "events-db", "psql", "-U", "postgres", "-d", "events",
            "-v", "ON_ERROR_STOP=1", "-c",
            f"UPDATE events SET available_seats = total_seats WHERE id = '{event_id}'; "
            f"DELETE FROM booking_seat_reservations WHERE event_id = '{event_id}';",
        )
        self.addCleanup(
            compose, "exec", "-T", "bookings-db", "psql", "-U", "postgres", "-d", "bookings",
            "-v", "ON_ERROR_STOP=1", "-c", f"DELETE FROM bookings WHERE event_id = '{event_id}';",
        )

        ids = [self.request("bookings", "POST", f"{historical}/book", 202, owner)["id"] for _ in range(10)]

        def all_have_status(status):
            return all(self.request("bookings", "GET", f"/bookings/{i}", 200, owner)["status"] == status
                       for i in ids)

        self.wait_until(lambda: all_have_status("Confirmed"), "The ten historical bookings did not confirm")
        self.request("bookings", "POST", f"{future}/book", 409, owner)
        now = datetime.now(timezone.utc)
        self.request("events", "PUT", historical, 204, admin, {
            "title": "Завершённое событие",
            "startAt": (now - timedelta(hours=2)).isoformat(),
            "endAt": (now - timedelta(hours=1)).isoformat(),
            "totalSeats": 10,
        })

        # Сдвигаем только время плановой сверки; решение о завершении принимает Events.
        compose("exec", "-T", "bookings-db", "psql", "-U", "postgres", "-d", "bookings",
                "-v", "ON_ERROR_STOP=1", "-c",
                f"UPDATE bookings SET next_check_at = now() WHERE event_id = '{event_id}';")
        self.wait_until(lambda: all_have_status("Completed"), "The completed event kept its bookings active")
        self.assertEqual(self.request("events", "GET", historical, 200)["availableSeats"], 0)

        accepted = self.request("bookings", "POST", f"{future}/book", 202, owner)["id"]
        self.addCleanup(self.request, "bookings", "DELETE", f"/bookings/{accepted}", 204, owner)

    def test_swagger_advertises_bearer_jwt(self):
        for service in PORTS:
            with self.subTest(service=service):
                self.request(service, "GET", "/swagger/index.html", 200)
                spec = self.request(service, "GET", "/openapi/v1.json", 200)
                self.assertTrue(spec["openapi"].startswith("3.1."))
                with urlopen(f"http://127.0.0.1:{PORTS[service]}/swagger/index.html", timeout=5) as page:
                    self.assertIn(b"/openapi/v1.json", page.read())
                bearer = spec["components"]["securitySchemes"]["Bearer"]
                self.assertEqual((bearer["type"], bearer["scheme"], bearer["bearerFormat"]),
                                 ("http", "bearer", "JWT"))
                schemas = spec["components"]["schemas"]
                if service == "bookings":
                    self.assertCountEqual(schemas["BookingStatus"]["enum"],
                                          ["Pending", "Confirmed", "Rejected", "Cancelled", "Completed"])
                    self.assertNotIn("userId", schemas["BookingResponse"]["properties"])
                    booking = spec["paths"]["/events/{id}/book"]["post"]
                    self.assertTrue(booking["security"])
                    self.assertTrue(any(p["name"].lower() == "idempotency-key" and p["in"] == "header"
                                        for p in booking["parameters"]))
                elif service == "events":
                    self.assertNotIn("isDeleted", schemas["EventResponse"]["properties"])
                    self.assertTrue(spec["paths"]["/events"]["post"]["security"])
                    self.assertFalse(spec["paths"]["/events"]["get"].get("security"))
                else:
                    self.assertFalse(spec["paths"]["/auth/login"]["post"].get("security"))

    def test_event_queries_filter_and_paginate_in_postgresql(self):
        admin = self.login("Admin")
        prefix = f"E2E {uuid4().hex}"
        start = datetime.now(timezone.utc).replace(microsecond=0) + timedelta(days=2)

        def create(title, day):
            date = start + timedelta(days=day)
            event_id = self.request("events", "POST", "/events", 201, admin, {
                "title": title,
                "startAt": date.isoformat(),
                "endAt": (date + timedelta(hours=1)).isoformat(),
                "totalSeats": 2,
            })["id"]
            self.addCleanup(self.request, "events", "DELETE", f"/events/{event_id}", (204, 404), admin)
            return event_id

        first = create(f"{prefix} первый", 0)
        second = create(f"{prefix} второй", 1)
        create(f"{prefix} за пределами", 2)
        create(f"Другой {uuid4().hex}", 0)
        deleted = create(f"{prefix} удалённый", 0)
        self.request("events", "DELETE", f"/events/{deleted}", 204, admin)

        filters = {
            "title": prefix.upper(),
            "from": start.isoformat(),
            "to": (start + timedelta(days=1, hours=1)).isoformat(),
            "pageSize": 1,
        }
        for page, ids in ((1, [first]), (2, [second]), (3, [])):
            with self.subTest(page=page):
                query = urlencode({**filters, "page": page})
                result = self.request("events", "GET", f"/events?{query}", 200)
                self.assertEqual([item["id"] for item in result["items"]], ids)
                self.assertEqual((result["totalCount"], result["totalPages"]), (2, 2))

        error = self.request("events", "GET", "/events?page=0", 400)
        self.assertEqual(error["status"], 400)

    @staticmethod
    def event_cache(event_path, command):
        event_id = event_path.rsplit("/", 1)[-1]
        return compose("exec", "-T", "redis", "redis-cli", "--raw", command, f"event:{event_id}")

    def test_event_card_cache_is_invalidated_by_crud(self):
        admin = self.login("Admin")
        event_path = self.create_event(admin, capacity=4)
        self.assertEqual(self.event_cache(event_path, "EXISTS"), "0")
        original = self.request("events", "GET", event_path, 200)
        self.assertEqual(json.loads(self.event_cache(event_path, "GET")), original)

        top = self.request("events", "GET", "/events/top", 200)
        self.update_card_title(event_path, admin, original, "E2E updated card")
        self.assertEqual(self.event_cache(event_path, "EXISTS"), "0")
        self.assertEqual(json.loads(compose("exec", "-T", "redis", "redis-cli", "--raw", "GET", "events:top10")), top)
        current = self.request("events", "GET", event_path, 200)
        self.assertEqual(current["title"], "E2E updated card")
        self.assertEqual(json.loads(self.event_cache(event_path, "GET")), current)

        self.request("events", "DELETE", event_path, 204, admin)
        self.assertEqual(self.event_cache(event_path, "EXISTS"), "0")
        problem = self.request("events", "GET", event_path, 404)
        self.assertEqual((problem["status"], problem["instance"]), (404, event_path))
        self.assertEqual(problem["title"], "Resource not found")
        self.assertEqual(self.event_cache(event_path, "EXISTS"), "0")

    def test_event_card_cache_is_invalidated_by_reservation_replay_and_release(self):
        event_path = self.create_event(self.login("Admin"), capacity=4)
        owner = self.login("User")
        self.assertEqual(self.request("events", "GET", event_path, 200)["availableSeats"], 4)
        self.assertEqual(self.event_cache(event_path, "EXISTS"), "1")
        booking = self.request("bookings", "POST", f"{event_path}/book", 202, owner)
        booking_path = f"/bookings/{booking['id']}"
        self.addCleanup(self.request, "bookings", "DELETE", booking_path, 204, owner)
        self.wait_until(
            lambda: self.request("bookings", "GET", booking_path, 200, owner)["status"] == "Confirmed",
            "Booking was not confirmed",
        )
        self.wait_until(lambda: self.event_cache(event_path, "EXISTS") == "0",
                        "Reservation did not invalidate the cached card")
        self.assertEqual(self.request("events", "GET", event_path, 200)["availableSeats"], 3)
        self.assertEqual(self.event_cache(event_path, "EXISTS"), "1")

        event_id = event_path.rsplit("/", 1)[-1]
        # Повтор той же команды в совместимом формате Kafka из старых версий.
        duplicate = {"bookingId": booking["id"], "eventId": event_id, "cancel": False}
        compose("exec", "-T", "kafka", "kafka-console-producer", "--bootstrap-server", "kafka:29092",
                "--topic", "booking-seat-commands", "--property", "parse.key=true", "--property", "key.separator=|",
                stdin=f"{event_id}|{json.dumps(duplicate)}\n")
        self.wait_until(lambda: self.event_cache(event_path, "EXISTS") == "0",
                        "A replayed reservation did not retry invalidation")
        self.assertEqual(self.request("events", "GET", event_path, 200)["availableSeats"], 3)
        self.assertEqual(self.event_cache(event_path, "EXISTS"), "1")

        self.request("bookings", "DELETE", booking_path, 204, owner)
        self.wait_until(lambda: self.event_cache(event_path, "EXISTS") == "0",
                        "Release did not invalidate the cached card")
        self.assertEqual(self.request("events", "GET", event_path, 200)["availableSeats"], 4)

    @unittest.skipUnless(os.environ.get("TEST_REDIS_INVALIDATION") == "1", "requires an isolated Compose stack")
    def test_event_update_survives_redis_outage_and_failed_invalidation(self):
        admin = self.login("Admin")
        event_path = self.create_event(admin, capacity=4)
        card = self.request("events", "GET", event_path, 200)
        self.assertEqual(json.loads(self.event_cache(event_path, "GET")), card)
        self.assertEqual(compose("exec", "-T", "redis", "redis-cli", "--raw", "SAVE"), "OK")
        title = "E2E updated during Redis outage"
        try:
            compose("stop", "redis")
            self.update_card_title(event_path, admin, card, title)
            event_id = card["id"]
            self.assertEqual(compose(
                "exec", "-T", "events-db", "psql", "-U", "postgres", "-d", "events", "-Atc",
                f"SELECT title FROM events WHERE id = '{event_id}'",
            ), title)
            self.assertEqual(self.request("events", "GET", event_path, 200)["title"], title)
        finally:
            compose("start", "--wait", "--wait-timeout", "45", "redis", timeout=60)

        self.assertEqual(json.loads(self.event_cache(event_path, "GET"))["title"], card["title"])
        remaining = int(self.event_cache(event_path, "PTTL"))
        self.assertGreater(remaining, 0)
        self.assertLessEqual(remaining, 300_000)
        self.wait_until(
            lambda: self.request("events", "GET", event_path, 200)["title"] == card["title"],
            "Events did not reconnect to Redis and serve the preserved cached card",
        )
        print(f"Redis outage: old card survived restart with {remaining / 1000:.1f}s TTL remaining", flush=True)

    @unittest.skipUnless(os.environ.get("TEST_KAFKA_OUTAGE") == "1", "requires an isolated Compose stack")
    def test_reservation_request_is_saved_while_kafka_is_offline(self):
        admin = self.login("Admin")
        for restart in range(1, 3):
            with self.subTest(restart=restart):
                self.check_reservation_after_kafka_restart(admin, restart)

    def check_reservation_after_kafka_restart(self, admin, restart):
        event_path = self.create_event(admin, capacity=1)
        try:
            compose("stop", "kafka")
            booking_id = self.request("bookings", "POST", f"{event_path}/book", 202, admin)["id"]
            self.addCleanup(self.request, "bookings", "DELETE", f"/bookings/{booking_id}", 204, admin)
            self.wait_until(
                lambda: compose(
                    "exec", "-T", "bookings-db", "psql", "-U", "postgres", "-d", "bookings", "-Atc",
                    'SELECT status FROM bookings JOIN booking_seat_command_outbox '
                    f"ON bookings.id = booking_seat_command_outbox.booking_id WHERE bookings.id = '{booking_id}'",
                ) == "Pending",
                "Pending booking and reservation command were not saved while Kafka was offline",
            )
            self.assertEqual(self.request("events", "GET", event_path, 200)["availableSeats"], 1)
        finally:
            compose("start", "--wait", "--wait-timeout", "75", "kafka", timeout=90)

        kafka_ready = time.monotonic()
        reserved_at = None

        def confirmed():
            nonlocal reserved_at
            seats = self.request("events", "GET", event_path, 200)["availableSeats"]
            if seats == 0 and reserved_at is None:
                reserved_at = time.monotonic()
            status = self.request("bookings", "GET", f"/bookings/{booking_id}", 200, admin)["status"]
            return reserved_at is not None and status == "Confirmed"

        self.wait_until(confirmed, f"Kafka restart {restart} did not confirm the booking within 35 seconds")
        print(
            f"Kafka restart {restart}: seat reserved after {reserved_at - kafka_ready:.1f}s, "
            f"booking confirmed after {time.monotonic() - kafka_ready:.1f}s",
            flush=True,
        )

    def test_only_one_booking_confirms_for_last_seat_and_cancellation_releases_it(self):
        admin = self.login("Admin")
        event_path = self.create_event(admin, capacity=1)
        owner = self.login("User")
        other = self.login("User")

        def book(token):
            booking_id = self.request("bookings", "POST", f"{event_path}/book", 202, token)["id"]
            return f"/bookings/{booking_id}", token

        with ThreadPoolExecutor(max_workers=2) as pool:
            requests = list(pool.map(book, (owner, other)))

        def terminal_statuses():
            statuses = [self.request("bookings", "GET", path, 200, token)["status"]
                        for path, token in requests]
            return statuses if "Pending" not in statuses else None

        statuses = self.wait_until(terminal_statuses, "Bookings did not reach terminal statuses")
        self.assertCountEqual(statuses, ["Confirmed", "Rejected"])
        self.assertEqual(self.request("events", "GET", event_path, 200)["availableSeats"], 0)
        conflict = self.request("events", "DELETE", event_path, 409, admin)
        self.assertEqual(conflict["title"], "Event has reservations")
        confirmed_path, token = requests[statuses.index("Confirmed")]
        self.request("bookings", "DELETE", confirmed_path, 204, token)
        self.request("bookings", "DELETE", confirmed_path, 204, token)
        self.wait_until(
            lambda: self.request("events", "GET", event_path, 200)["availableSeats"] == 1,
            "Cancellation did not release the reserved seat",
        )
        next_path, next_token = book(other)
        self.addCleanup(self.request, "bookings", "DELETE", next_path, 204, next_token)
        self.wait_until(
            lambda: self.request("bookings", "GET", next_path, 200, next_token)["status"] == "Confirmed",
            "A new booking did not obtain the released seat",
        )
        event_id = event_path.rsplit("/", 1)[1]
        cancelled_id = confirmed_path.rsplit("/", 1)[1]
        marker_id = str(uuid4())
        legacy_marker_id = str(uuid4())
        commands = [
            {"command": "release", "bookingId": cancelled_id, "eventId": event_id},
            {"bookingId": marker_id, "eventId": str(uuid4()), "command": "release"},
            {"bookingId": legacy_marker_id, "eventId": str(uuid4()), "cancel": True},
        ]
        records = "".join(f"{event_id}|{json.dumps(command)}\n" for command in commands)
        compose(
            "exec", "-T", "kafka", "kafka-console-producer", "--bootstrap-server", "kafka:29092",
            "--topic", "booking-seat-commands", "--property", "parse.key=true",
            "--property", "key.separator=|", stdin=records,
        )
        self.wait_until(
            lambda: compose(
                "exec", "-T", "events-db", "psql", "-U", "postgres", "-d", "events", "-Atc",
                "SELECT count(*) FROM booking_seat_reservations WHERE cancelled AND "
                f"booking_id IN ('{marker_id}', '{legacy_marker_id}')",
            ) == "2",
            "Events did not process both command formats after the duplicate cancellation",
        )
        self.assertEqual(self.request("events", "GET", event_path, 200)["availableSeats"], 0)

    def test_authorization_booking_confirmation_and_duplicate(self):
        admin = self.login("Admin")
        owner = self.login("User")
        other = self.login("User")
        now = datetime.now(timezone.utc)
        event = {
            "title": f"E2E {uuid4().hex}",
            "startAt": (now + timedelta(days=1)).isoformat(),
            "endAt": (now + timedelta(days=2)).isoformat(),
            "totalSeats": 3,
        }
        self.request("events", "POST", "/events", 401, payload=event, expect_auth_problem=True)
        self.request("events", "POST", "/events", 403, owner, event, expect_auth_problem=True)
        event_id = self.request("events", "POST", "/events", 201, admin, event)["id"]
        event_path = f"/events/{event_id}"
        self.addCleanup(self.delete_event_after_releases, event_path, admin)
        self.request("events", "PUT", event_path, 403, owner, event)
        self.request("events", "DELETE", event_path, 403, owner)
        self.assertEqual(self.request("events", "GET", event_path, 200)["availableSeats"], 3)

        self.request("bookings", "POST", f"{event_path}/book", 401, expect_auth_problem=True)
        booking = self.request("bookings", "POST", f"{event_path}/book", 202, owner)
        self.assertEqual(booking["status"], "Pending")
        booking_path = f"/bookings/{booking['id']}"
        self.addCleanup(self.request, "bookings", "DELETE", booking_path, 204, owner)
        problem = self.request("bookings", "GET", booking_path, 403, other, expect_auth_problem=True)
        self.assertEqual(problem["detail"], "Недостаточно прав для выполнения операции.")
        self.request("bookings", "DELETE", booking_path, 401)

        def confirmed_booking():
            current = self.request("bookings", "GET", booking_path, 200, owner)
            seats = self.request("events", "GET", event_path, 200)["availableSeats"]
            return current if current["status"] == "Confirmed" and seats == 2 else None

        confirmed = self.wait_until(confirmed_booking, "Kafka confirmation did not reduce available seats")
        saved = compose(
            "exec", "-T", "bookings-db", "psql", "-U", "postgres", "-d", "bookings", "-Atc",
            f"SELECT user_id, status FROM bookings WHERE id = '{confirmed['id']}'",
        )
        user_id, status = saved.split("|")
        self.assertEqual(status, "Confirmed")
        duplicate = {
            "bookingId": confirmed["id"], "eventId": event_id, "userId": user_id,
            "seatCount": 1, "confirmedAt": confirmed["processedAt"],
        }
        # Сообщение с тем же ключом позволяет дождаться обработки дубля в том же разделе.
        marker = {**duplicate, "bookingId": str(uuid4()), "eventId": str(uuid4())}
        records = "".join(f"{event_id}|{json.dumps(message)}\n" for message in (duplicate, marker))
        compose(
            "exec", "-T", "kafka", "kafka-console-producer", "--bootstrap-server", "kafka:29092",
            "--topic", "booking-confirmed", "--property", "parse.key=true",
            "--property", "key.separator=|", stdin=records,
        )
        self.wait_until(
            lambda: compose(
                "exec", "-T", "events-db", "psql", "-U", "postgres", "-d", "events", "-Atc",
                f"SELECT count(*) FROM processed_booking_confirmations WHERE booking_id = '{marker['bookingId']}'",
            ) == "1",
            "Events did not reach the Kafka record after the duplicate",
        )
        self.assertEqual(self.request("events", "GET", event_path, 200)["availableSeats"], 2)


if __name__ == "__main__":
    unittest.main(verbosity=2)
