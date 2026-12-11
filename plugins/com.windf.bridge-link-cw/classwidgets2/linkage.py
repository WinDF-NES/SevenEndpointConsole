"""Pure rule matching for the SevenEndpoint Class Widgets 2 link.

This module deliberately has no Qt or Class Widgets imports. Configuration can
be validated and rules can be regression-tested without starting the desktop
host. State paths use dotted lookups, for example ``scan.threats``.
"""
from __future__ import annotations

import json
import re
from typing import Any, Mapping


TARGETS = frozenset({"security", "scan", "course"})
UPDATE_FIELDS = frozenset({"title", "value", "detail", "tone", "progress"})
_OPERATORS = frozenset({"eq", "ne", "gt", "ge", "lt", "le", "contains", "in"})
_PLACEHOLDER = re.compile(r"\{([a-zA-Z0-9_.-]+)\}")
_FULL_PLACEHOLDER = re.compile(r"^\{([a-zA-Z0-9_.-]+)\}$")


DEFAULT_RULES = [
    {
        "name": "Bridge 离线",
        "all": [{"path": "bridge.online", "eq": False}],
        "targets": ["security", "scan"],
        "set": {
            "title": "SevenEndpoint 未连接",
            "value": "离线",
            "detail": "请启动控制台并开启本机 Bridge",
            "tone": "muted",
            "progress": 0,
        },
    },
    {
        "name": "发现威胁",
        "all": [{"path": "scan.threats", "gt": 0}],
        "targets": ["security", "scan"],
        "set": {
            "title": "SevenEndpoint 防护告警",
            "value": "发现 {scan.threats} 个威胁",
            "detail": "来源 {scan.source} · 已检查 {scan.checked} 个文件",
            "tone": "danger",
            "progress": "{scan.percent}",
        },
    },
    {
        "name": "扫描进行中",
        "all": [{"path": "scan.active", "eq": True}],
        "targets": ["security", "scan"],
        "set": {
            "title": "SevenEndpoint 实时扫描",
            "value": "扫描中 {scan.percent}%",
            "detail": "{scan.checked}/{scan.total} · {scan.current}",
            "tone": "accent",
            "progress": "{scan.percent}",
        },
    },
    {
        "name": "课程进行中",
        "all": [
            {"path": "runtime.status", "in": ["class", "preparation", "activity"]}
        ],
        "targets": ["course"],
        "set": {
            "title": "当前课程",
            "value": "{runtime.title}",
            "detail": "剩余 {runtime.remaining} · 下一项 {runtime.next}",
            "tone": "accent",
            "progress": "{runtime.progress_percent}",
        },
    },
]
DEFAULT_RULES_JSON = json.dumps(DEFAULT_RULES, ensure_ascii=False, indent=2)


class RuleError(ValueError):
    """A user-editable rule document is malformed."""


def read_path(state: Mapping[str, Any], path: str) -> Any:
    """Read a dotted path without leaking attribute access into rule objects."""
    value: Any = state
    for part in path.split("."):
        if not isinstance(value, Mapping) or part not in value:
            return None
        value = value[part]
    return value


def _validate_condition(raw: Any) -> None:
    if not isinstance(raw, dict):
        raise RuleError("每个条件都必须是 JSON 对象")
    path = raw.get("path")
    if not isinstance(path, str) or not path.strip() or ".." in path:
        raise RuleError("条件缺少有效的 path")
    operators = [key for key in raw if key in _OPERATORS]
    if len(operators) != 1:
        raise RuleError(f"条件 {path} 必须且只能包含一个比较操作符")
    if operators[0] == "in" and not isinstance(raw["in"], (list, tuple, set)):
        raise RuleError(f"条件 {path} 的 in 值必须是数组")


def _compare(actual: Any, operator: str, expected: Any) -> bool:
    try:
        if operator == "eq":
            return actual == expected
        if operator == "ne":
            return actual != expected
        if operator == "gt":
            return actual > expected
        if operator == "ge":
            return actual >= expected
        if operator == "lt":
            return actual < expected
        if operator == "le":
            return actual <= expected
        if operator == "contains":
            return expected in actual
        if operator == "in":
            return actual in expected
    except (TypeError, ValueError):
        # A missing course or an empty scan must behave as a non-match, never
        # break every component because one comparison received null.
        return False
    return False


def _render(value: Any, state: Mapping[str, Any]) -> Any:
    if not isinstance(value, str):
        return value
    full = _FULL_PLACEHOLDER.fullmatch(value)
    if full:
        resolved = read_path(state, full.group(1))
        return "" if resolved is None else resolved

    def replace(match: re.Match[str]) -> str:
        resolved = read_path(state, match.group(1))
        return "" if resolved is None else str(resolved)

    return _PLACEHOLDER.sub(replace, value)


class LinkageRules:
    """Validated, ordered rules with independent first-match semantics.

    Every target uses the first matching rule that names it. One rule can fan
    out to several components without preventing a later rule from driving a
    different target.
    """

    def __init__(self, raw: str):
        try:
            document = json.loads(raw)
        except (TypeError, json.JSONDecodeError) as error:
            raise RuleError(f"规则不是有效 JSON：{error}") from error
        if not isinstance(document, list):
            raise RuleError("规则根节点必须是数组")

        self._rules: list[dict[str, Any]] = []
        for index, candidate in enumerate(document):
            self._rules.append(self._validate_rule(candidate, index))

    @staticmethod
    def _validate_rule(candidate: Any, index: int) -> dict[str, Any]:
        label = f"规则 {index + 1}"
        if not isinstance(candidate, dict):
            raise RuleError(f"{label} 必须是 JSON 对象")
        name = candidate.get("name", label)
        if not isinstance(name, str) or not name.strip():
            raise RuleError(f"{label} 的 name 必须是非空字符串")
        if not isinstance(candidate.get("enabled", True), bool):
            raise RuleError(f"{name} 的 enabled 必须是布尔值")

        groups = [key for key in ("all", "any") if key in candidate]
        if len(groups) != 1 or not isinstance(candidate[groups[0]], list) or not candidate[groups[0]]:
            raise RuleError(f"{name} 必须包含非空 all 或 any 条件数组（二选一）")
        for condition in candidate[groups[0]]:
            _validate_condition(condition)

        targets = candidate.get("targets")
        if not isinstance(targets, list) or not targets:
            raise RuleError(f"{name} 必须包含非空 targets 数组")
        if any(target not in TARGETS for target in targets):
            raise RuleError(f"{name} 包含未知目标；可用值为 security、scan、course")
        if len(set(targets)) != len(targets):
            raise RuleError(f"{name} 的 targets 不能重复")

        updates = candidate.get("set")
        if not isinstance(updates, dict) or not updates:
            raise RuleError(f"{name} 必须包含非空 set 对象")
        unknown = set(updates) - UPDATE_FIELDS
        if unknown:
            raise RuleError(f"{name} 包含不支持的更新字段：{', '.join(sorted(unknown))}")
        return {
            "name": name.strip(),
            "enabled": candidate.get("enabled", True),
            "group": groups[0],
            "conditions": candidate[groups[0]],
            "targets": list(targets),
            "set": dict(updates),
        }

    @property
    def count(self) -> int:
        return len(self._rules)

    def _matches(self, rule: Mapping[str, Any], state: Mapping[str, Any]) -> bool:
        def evaluate(condition: Mapping[str, Any]) -> bool:
            operator = next(key for key in condition if key in _OPERATORS)
            actual = read_path(state, condition["path"])
            return _compare(actual, operator, condition[operator])

        results = (evaluate(condition) for condition in rule["conditions"])
        return all(results) if rule["group"] == "all" else any(results)

    def apply(
        self,
        state: Mapping[str, Any],
        base: Mapping[str, Mapping[str, Any]],
    ) -> dict[str, dict[str, Any]]:
        result = {target: dict(base[target]) for target in TARGETS}
        matched: set[str] = set()
        for rule in self._rules:
            if not rule["enabled"] or all(target in matched for target in rule["targets"]):
                continue
            if not self._matches(rule, state):
                continue
            for target in rule["targets"]:
                if target in matched:
                    continue
                for key, value in rule["set"].items():
                    result[target][key] = _render(value, state)
                matched.add(target)
        return result
