import argparse
import json
import os
import sys
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen


def main():
    parser = argparse.ArgumentParser(description="Run read-only MDM API smoke tests.")
    parser.add_argument("--base-url", default="http://127.0.0.1:25080")
    args = parser.parse_args()
    api_key = os.environ.get("MDM_API_KEY")
    token = os.environ.get("MDM_BEARER_TOKEN")

    def get(path, expected=200, *, anonymous=False, bearer=False):
        headers = {"X-Api-Key": api_key} if api_key and not anonymous and path.startswith("/api/") else {}
        if bearer:
            headers = {"Authorization": f"Bearer {token}"}
        try:
            response = urlopen(Request(args.base_url.rstrip("/") + path, headers=headers), timeout=5)
        except HTTPError as error:
            response = error
        with response:
            if response.code != expected:
                raise ValueError(f"{path}: expected HTTP {expected}, got {response.code}")
            body = json.load(response) if expected == 200 else None
            return body, response.headers

    def check(condition, message):
        if not condition:
            raise ValueError(message)

    def health_check():
        health, _ = get("/healthz")
        check(health["status"] == "healthy", "API health")

    def readiness_check():
        ready, _ = get("/readyz")
        check(ready["status"] == "ready", "Database readiness")

    def province_check():
        provinces, headers = get("/api/v2/locations/provinces")
        check(provinces["version"] == headers.get("X-Location-Catalog-Version")
              and len(provinces["items"]) == 31
              and {"code": "00", "name": "مرکزی"} in provinces["items"], "Province catalog")

    counties_path = "/api/v2/locations/provinces/{}/counties"

    def county_check():
        counties, _ = get(counties_path.format("00"))
        check(counties["provinceCode"] == "00"
              and any(item["name"] == "اراک" for item in counties["items"]), "Markazi counties")

    routes = (
        "users/summary", "users", "roles", "permissions",
        "subscribers", "tenants", "operating-units", "alerts", "dashboard/map",
        "meter-models", "communication-modules", "meters",
        "audit/events", "command-catalog",
    )
    cases = [
        ("health", health_check),
        ("readiness", readiness_check),
        ("authenticated provinces", province_check),
        ("counties", county_check),
        ("malformed province", lambda: get(counties_path.format("abc"), 400)),
        ("unknown province", lambda: get(counties_path.format("99"), 404)),
        ("public province catalog", lambda: get("/api/v2/locations/provinces", anonymous=True)),
        ("public county catalog", lambda: get(counties_path.format("00"), anonymous=True)),
        ("meters require credentials", lambda: get("/api/v2/meters", 401, anonymous=True)),
        ("dashboard requires a time range", lambda: get("/api/v2/dashboard", 400)),
        ("dashboard", lambda: get("/api/v2/dashboard?from=2026-10-26T00:00:00Z"
                                  "&to=2026-10-27T00:00:00Z&granularity=daily")),
    ]
    for route in ("auth/me", "users/me"):
        cases.append((f"{route} rejects API key", lambda route=route: get(f"/api/v2/{route}", 401)))
        if token:
            cases.append((f"{route} with session", lambda route=route: get(f"/api/v2/{route}", bearer=True)))
        else:
            print(f"SKIP: {route} with session (set MDM_BEARER_TOKEN)")
    cases.extend(
        (route, lambda route=route: get(f"/api/v2/{route}"))
        for route in routes
    )
    failures = 0
    for label, run in cases:
        try:
            run()
            print(f"PASS: {label}")
        except (OSError, URLError, ValueError, KeyError, TypeError) as error:
            print(f"FAIL [{label}]: {error}", file=sys.stderr)
            failures += 1
    print(f"{len(cases) - failures} passed, {failures} failed")
    return int(bool(failures))


if __name__ == "__main__":
    sys.exit(main())
