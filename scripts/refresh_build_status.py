#!/usr/bin/env python3
"""Read-only public CI monitor. Never install artifacts or modify source branches."""
import argparse
import datetime
import html
import json
import os
import pathlib
import urllib.request

OWNER = "mishakov1c"
ROWS = [
    ("AppShelf — beta", "app_shelf", "Publish AppShelf beta", "beta"),
    ("AppShelf — stable", "app_shelf", "Publish approved AppShelf release", "stable"),
    ("AppShelf — сборка main", "app_shelf", "Build Windows application", "main"),
    ("AppShelf — сборка разработки", "app_shelf", "Build Windows application", "dev"),
    ("Мой день — релиз", "app_shelf_myday", "Build MyDayPlugin", "release"),
    ("Мой день — CI", "app_shelf_myday", "Build MyDayPlugin", "main"),
    ("Буфер обмена — публикация stable", "app_shelf_clipboard", "Promote accepted ClipboardPlugin", "promote"),
    ("Буфер обмена — CI", "app_shelf_clipboard", "ClipboardPlugin Rust build and acceptance", "main"),
    ("Сеть — релиз", "app_shelf_network", "Build and test NetworkPlugin", "release"),
    ("Сеть — CI", "app_shelf_network", "Build and test NetworkPlugin", "main"),
]
STATUS = {"success": "🟢 Успешно", "failure": "🔴 Ошибка", "cancelled": "⚪ Отменён",
          "timed_out": "🔴 Тайм-аут", "action_required": "🟠 Требуется действие",
          "in_progress": "🟡 Выполняется", "queued": "🟡 В очереди",
          "requested": "🟡 Запрошен", "waiting": "🟡 Ожидание",
          "pending": "🟡 Ожидание", "startup_failure": "🔴 Ошибка запуска"}

def fetch(repo):
    url = f"https://api.github.com/repos/{OWNER}/{repo}/actions/runs?per_page=100"
    headers = {"Accept": "application/vnd.github+json", "User-Agent": "AppShelf-build-monitor",
               "X-GitHub-Api-Version": "2022-11-28"}
    token = os.environ.get("GH_TOKEN")
    if token:
        headers["Authorization"] = "Bearer " + token
    with urllib.request.urlopen(urllib.request.Request(url, headers=headers), timeout=20) as response:
        return json.load(response)["workflow_runs"]

def matches(run, workflow, mode):
    name, branch = run.get("name", ""), run.get("head_branch", "")
    title = run.get("display_title", "")
    if mode == "promote":
        return name.startswith(workflow) or name.startswith(".github/workflows/promote-")
    if name != workflow:
        return False
    if mode == "beta":
        return title.startswith("release-beta: AppShelf ")
    if mode == "stable":
        return branch == "main" and title.startswith("release:")
    if mode == "release":
        return branch == "main" and title.startswith(("release-preview:", "release:"))
    if mode == "dev":
        return branch.startswith(("feature/", "fix/")) and not title.startswith("release-beta:")
    return branch == "main" and not (name == "Build Windows application" and title.startswith("release:"))

def select(runs, workflow, mode):
    relevant = [r for r in runs if matches(r, workflow, mode)
                and r.get("conclusion") not in ("skipped", "neutral")]
    relevant.sort(key=lambda r: (r.get("created_at", ""), r["id"]), reverse=True)
    active = [r for r in relevant if r.get("status") != "completed"]
    done = [r for r in relevant if r.get("status") == "completed"]
    return (active[0] if active else None, done[0] if done else None)

def cell(run, repo):
    if not run:
        return "—"
    key = run.get("conclusion") if run.get("status") == "completed" else run.get("status")
    label = STATUS.get(key, "⚪ " + str(key or "неизвестно"))
    title = html.escape(run.get("display_title", ""), quote=False).replace("|", "&#124;").replace("\n", " ")
    # Never use URL supplied by remote data as a Markdown destination.
    url = f"https://github.com/{OWNER}/{repo}/actions/runs/{int(run['id'])}"
    return f"[{label}]({url}) · {title} · {run.get('created_at', '')[:16].replace('T', ' ')} UTC"

def render(data):
    lines = ["# Мониторинг сборок AppShelf — фактические запуски", "",
             "Обновите страницу браузера. Сводка обновляется отдельным workflow каждые 10 минут и после завершения CI ядра; возможна задержка GitHub Actions.",
             "Пропущенные и нейтральные запуски не маскируют ошибки. Активная попытка показана отдельно от последнего завершённого запуска.",
             "", "| Компонент | Активная попытка | Последний завершённый запуск | История |",
             "|---|---|---|---|"]
    for label, repo, workflow, mode in ROWS:
        if repo not in data:
            active, done = "⚪ Нет данных API", "⚪ Нет данных API"
        else:
            a, d = select(data[repo], workflow, mode)
            active, done = cell(a, repo), cell(d, repo)
        lines.append(f"| {label} | {active} | {done} | [Actions](https://github.com/{OWNER}/{repo}/actions) |")
    lines.extend(["", "Источник: последние 100 запусков каждого публичного репозитория. «—» означает отсутствие подходящего запуска в этом окне, а не успех. Статус релизного workflow не заменяет проверку опубликованного файла.",
                  "", "[Стандартные индикаторы и ссылки](https://github.com/mishakov1c/app_shelf/blob/main/BUILD_STATUS.md)", ""])
    return "\n".join(lines)

def self_test():
    def run(i, status, conclusion, title, name="Publish AppShelf beta", branch="feature/test"):
        return dict(id=i, status=status, conclusion=conclusion, display_title=title, name=name,
                    head_branch=branch, created_at=f"2026-12-02T15:{i:02}:00Z")
    rows = [run(4, "completed", "skipped", "docs: update roadmap"),
            run(3, "in_progress", None, "release-beta: AppShelf 2.28.0-beta.5"),
            run(2, "completed", "failure", "release-beta: AppShelf 2.28.0-beta.5"),
            run(1, "completed", "success", "release-beta: AppShelf 2.28.0-beta.4")]
    a, d = select(rows, "Publish AppShelf beta", "beta")
    assert a["id"] == 3 and d["id"] == 2
    assert select(rows[:1], "Publish AppShelf beta", "beta") == (None, None)
    print("PASS: skipped documentation does not mask release failure; retry and previous result shown independently")

if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", type=pathlib.Path)
    parser.add_argument("--self-test", action="store_true")
    args = parser.parse_args()
    if args.self_test:
        self_test()
    else:
        data = {}
        for repo in dict.fromkeys(row[1] for row in ROWS):
            try:
                data[repo] = fetch(repo)
            except (OSError, ValueError, KeyError) as error:
                print(f"API unavailable for {repo}: {type(error).__name__}")
        body = render(data)
        if args.output is None:
            print(body)
        else:
            args.output.write_text(body, encoding="utf-8")
