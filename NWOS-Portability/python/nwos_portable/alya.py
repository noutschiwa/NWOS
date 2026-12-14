from __future__ import annotations

import asyncio
from datetime import datetime, timezone
import ipaddress
import json
import os
from pathlib import Path
import urllib.error
import urllib.parse
import urllib.request
from typing import Any, Awaitable, Callable, Protocol
from uuid import uuid4

from .contracts import (
    ModuleMessage,
    ModuleMessageOutcome,
    ModuleMessageResult,
    PermissionScope,
)
from .json_storage import write_json_atomic


MODULE_ID = "nwos.alya"
_SYSTEM_PROMPT = (
    "Du bist Alya, die hilfreiche Benutzerkontakt-KI von NWOS. Antworte auf "
    "Deutsch, freundlich und klar. Du hast keinen Zugriff auf den Computer und "
    "kannst keine Aktionen ausführen. Behaupte niemals, Systemeinstellungen "
    "geändert oder Befehle ausgeführt zu haben."
)
_MAX_MESSAGE_LENGTH = 4_000
_MAX_CONVERSATION_LENGTH = 16_000
_MAX_RESPONSE_BYTES = 1_048_576
_VALID_TONES = {"sachlich": "Sachlich", "freundlich": "Freundlich"}
_OPENAI_URL = "https://api.openai.com/v1/chat/completions"
_DEFAULT_LOCAL_URL = "http://127.0.0.1:11434/v1/chat/completions"
_DEFAULT_LOCAL_MODEL = "llama3.2"
_LOCAL_TIMEOUT = 300.0


def local_ai_enabled() -> bool:
    provider = os.environ.get("NWOS_AI_PROVIDER", "").strip().lower()
    if provider in {"", "openai"}:
        return False
    if provider == "local":
        return True
    raise RuntimeError(
        f"Unbekannter NWOS_AI_PROVIDER {provider!r}. Erlaubt sind 'local' und 'openai'."
    )


def _require_loopback(url: str) -> None:
    parsed = urllib.parse.urlsplit(url)
    hostname = (parsed.hostname or "").lower()
    try:
        is_loopback = hostname == "localhost" or ipaddress.ip_address(hostname).is_loopback
    except ValueError:
        is_loopback = False
    if (
        parsed.scheme not in {"http", "https"}
        or not is_loopback
        or parsed.username is not None
        or parsed.password is not None
        or parsed.fragment
    ):
        raise RuntimeError(
            "Lokale KI: Die URL muss ein HTTP(S)-Endpunkt auf diesem Rechner sein "
            "(127.0.0.1, localhost oder ::1), ohne Zugangsdaten."
        )


class _NoRedirectHandler(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, request, file_pointer, code, message, headers, new_url):
        return None


class ChatCompleter(Protocol):
    async def complete(self, system_prompt: str, messages: list[dict[str, str]]) -> str: ...


CardinalMessenger = Callable[[ModuleMessage], Awaitable[ModuleMessageResult]]


class OpenAiChatClient:
    """OpenAI-compatible NWOS chat client using only Python's standard library."""

    def __init__(
        self,
        api_key: str | None = None,
        model: str | None = None,
        timeout: float | None = None,
    ) -> None:
        self._local = local_ai_enabled()
        self._api_key = (
            os.environ.get("OPENAI_API_KEY", "").strip()
            if api_key is None
            else api_key.strip()
        )
        if self._local:
            self._url = os.environ.get("NWOS_LOCAL_AI_URL", "").strip() or _DEFAULT_LOCAL_URL
            configured_model = os.environ.get("NWOS_LOCAL_AI_MODEL", "").strip()
            default_model = _DEFAULT_LOCAL_MODEL
        else:
            self._url = _OPENAI_URL
            configured_model = os.environ.get("OPENAI_MODEL", "").strip()
            default_model = "gpt-4o-mini"
        self._model = (configured_model if model is None else model.strip()) or default_model
        if timeout is None:
            timeout = _LOCAL_TIMEOUT if self._local else 90.0
        if timeout <= 0:
            raise ValueError("timeout must be positive")
        self._timeout = timeout

    async def complete(self, system_prompt: str, messages: list[dict[str, str]]) -> str:
        if not self._local and not self._api_key:
            raise RuntimeError(
                "OpenAI ist nicht konfiguriert. Setze OPENAI_API_KEY als "
                "Benutzer- oder Systemumgebungsvariable und starte NWOS neu."
            )
        if not messages or len(messages) > 20:
            raise ValueError("Der Chat muss 1 bis 20 Nachrichten enthalten.")
        if any(message["role"] not in {"user", "assistant"} for message in messages):
            raise ValueError("Ungültige oder zu lange Chat-Nachricht.")
        if (
            any(len(message["content"]) > _MAX_MESSAGE_LENGTH for message in messages)
            or sum(len(message["content"]) for message in messages)
            > _MAX_CONVERSATION_LENGTH
        ):
            raise ValueError("Der Chat-Verlauf überschreitet das erlaubte Größenlimit.")
        payload = {
            "model": self._model,
            "messages": [
                {"role": "system", "content": system_prompt},
                *messages,
            ],
        }
        return await asyncio.to_thread(self._complete_sync, payload)

    async def check_local_availability(self) -> str | None:
        if not self._local:
            return None
        return await asyncio.to_thread(self._check_local_availability_sync)

    def _check_local_availability_sync(self) -> str | None:
        try:
            _require_loopback(self._url)
            endpoint = urllib.parse.urlsplit(self._url)
            status_url = urllib.parse.urlunsplit(
                (endpoint.scheme, endpoint.netloc, "/api/tags", "", "")
            )
            request = urllib.request.Request(status_url, method="GET")
            opener = urllib.request.build_opener(
                urllib.request.ProxyHandler({}),
                _NoRedirectHandler,
            )
            with opener.open(request, timeout=3) as response:
                if not 200 <= response.status < 300:
                    return (
                        f"Ollama antwortet unter {status_url} mit HTTP {response.status}. "
                        "Bitte prüfe, ob Ollama läuft."
                    )
                response_body = response.read(_MAX_RESPONSE_BYTES + 1)
            if len(response_body) > _MAX_RESPONSE_BYTES:
                return "Ollama hat eine ungültig große Modellliste zurückgegeben."
            document = json.loads(response_body)
            models = document.get("models") if isinstance(document, dict) else None
            if not isinstance(models, list):
                return (
                    "Ollama hat keine gültige Modellliste zurückgegeben. "
                    "Bitte aktualisiere oder starte Ollama neu."
                )
            model_available = any(
                isinstance(entry, dict)
                and isinstance(entry.get("name"), str)
                and (
                    entry["name"].casefold() == self._model.casefold()
                    or entry["name"].casefold().startswith(
                        (self._model + ":").casefold()
                    )
                )
                for entry in models
            )
            if model_available:
                return None
            return (
                f"Ollama läuft, aber das Modell „{self._model}“ fehlt. "
                f"Öffne PowerShell und führe `ollama pull {self._model}` aus."
            )
        except RuntimeError as error:
            return str(error)
        except (urllib.error.URLError, TimeoutError, OSError):
            return (
                "Ollama ist nicht erreichbar. Starte Ollama über das Startmenü "
                "oder installiere es erneut. "
                f"Erwarteter lokaler Endpunkt: {self._url}"
            )
        except (json.JSONDecodeError, TypeError, ValueError):
            return "Ollama hat eine ungültige Modellliste zurückgegeben. Bitte starte Ollama neu."

    def _complete_sync(self, payload: dict[str, Any]) -> str:
        label = "Lokale KI" if self._local else "OpenAI"
        if self._local:
            _require_loopback(self._url)
        body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
        request = urllib.request.Request(
            self._url,
            data=body,
            headers={
                **({"Authorization": f"Bearer {self._api_key}"} if not self._local else {}),
                "Content-Type": "application/json",
            },
            method="POST",
        )
        try:
            if self._local:
                opener = urllib.request.build_opener(
                    urllib.request.ProxyHandler({}),
                    _NoRedirectHandler,
                )
                response_context = opener.open(request, timeout=self._timeout)
            else:
                response_context = urllib.request.urlopen(request, timeout=self._timeout)
            with response_context as response:
                response_body = response.read(_MAX_RESPONSE_BYTES + 1)
                status_code = response.status
        except urllib.error.HTTPError as error:
            response_body = error.read(_MAX_RESPONSE_BYTES + 1)
            detail = self._limit_error_text(response_body.decode("utf-8", errors="replace"))
            raise RuntimeError(
                f"{label} antwortete mit HTTP {error.code}: {detail}"
            ) from error
        except urllib.error.URLError as error:
            if not self._local:
                raise
            raise RuntimeError(
                "Lokale KI nicht erreichbar. Läuft Ollama oder ein kompatibler lokaler "
                f"KI-Server unter {self._url}, und ist das Modell '{self._model}' geladen?"
            ) from error

        if len(response_body) > _MAX_RESPONSE_BYTES:
            raise ValueError(f"{label}-Antwort überschreitet das erlaubte Größenlimit.")
        if not 200 <= status_code < 300:
            raise RuntimeError(f"{label} antwortete mit HTTP {status_code}.")
        try:
            document = json.loads(response_body)
            content = document["choices"][0]["message"]["content"]
        except (json.JSONDecodeError, KeyError, IndexError, TypeError) as error:
            raise ValueError(f"{label}-Antwort enthält keine Chat-Nachricht.") from error
        if not isinstance(content, str) or not content.strip():
            raise ValueError(f"{label}-Antwort enthält keine Chat-Nachricht.")
        return content

    @staticmethod
    def _limit_error_text(text: str) -> str:
        normalized = " ".join(text.split())
        return normalized if len(normalized) <= 500 else normalized[:500] + "..."


class AlyaModule:
    """Portable implementation of NWOS Alya's Cardinal message contract."""

    def __init__(
        self,
        state_directory: str | os.PathLike[str],
        *,
        messenger: CardinalMessenger | None = None,
        chat_client: ChatCompleter | None = None,
        started: bool = False,
    ) -> None:
        self._settings_path = Path(state_directory) / "settings.json"
        self._settings = self._load_settings()
        self._messenger = messenger
        self._chat_client = chat_client or OpenAiChatClient()
        self._started = started
        self._local_ai_message: str | None = None

    async def start(self) -> None:
        self._started = True
        self._local_ai_message = await self._check_local_ai()

    async def stop(self) -> None:
        self._started = False

    async def handle_message(self, message: ModuleMessage) -> ModuleMessage:
        if message.message_type == "alya.greet":
            result: Any = {"text": self._build_greeting(self._current_tone())}
        elif message.message_type == "alya.statusReport":
            result = await self._build_status_report()
        elif message.message_type == "chat.status":
            self._local_ai_message = await self._check_local_ai()
            result = {
                "status": "ready" if self._started else "not_started",
                "moduleId": MODULE_ID,
                "displayName": "Alya",
                "localAiMessage": self._local_ai_message,
            }
        elif message.message_type == "alya.setTone":
            result = self._set_tone(message.payload_json)
        elif message.message_type == "alya.getTone":
            result = {"tone": self._current_tone()}
        elif message.message_type == "alya.chat":
            messages = self._read_chat_messages(message.payload_json)
            result = {
                "reply": await self._chat_client.complete(_SYSTEM_PROMPT, messages)
            }
        else:
            raise NotImplementedError(
                f"Unbekannter MessageType {message.message_type!r} für {MODULE_ID}."
            )

        return ModuleMessage(
            message_id=uuid4().hex,
            source_module_id=MODULE_ID,
            target_module_id=message.source_module_id,
            message_type=f"{message.message_type}.result",
            payload_json=json.dumps(result, separators=(",", ":"), ensure_ascii=False),
            required_scope=PermissionScope.NONE,
            created_at=datetime.now().astimezone(),
        )

    async def _check_local_ai(self) -> str | None:
        checker = getattr(self._chat_client, "check_local_availability", None)
        if checker is None:
            return None
        return await checker()

    async def _build_status_report(self) -> dict[str, Any]:
        entries: list[dict[str, str]] = []
        if self._messenger is None:
            entries.append(
                {
                    "category": "Hinweis",
                    "text": "Keine Verbindung zu Cardinal - Lagebericht ist unvollständig.",
                }
            )
        else:
            request = ModuleMessage.create(
                MODULE_ID,
                "nwos.alice",
                "alice.getRecentEvents",
                json.dumps({"count": 5}),
                PermissionScope.NONE,
            )
            result: ModuleMessageResult = await self._messenger(request)
            if result.outcome != ModuleMessageOutcome.DELIVERED or result.response is None:
                outcome = {
                    ModuleMessageOutcome.DENIED: "Denied",
                    ModuleMessageOutcome.MODULE_FAILURE: "ModuleFailure",
                    ModuleMessageOutcome.PENDING_USER_CONFIRMATION: "PendingUserConfirmation",
                }.get(result.outcome, "Unknown")
                reason = result.reason or ""
                entries.append(
                    {
                        "category": "Sicherheit",
                        "text": f"Sicherheitsstatus konnte nicht abgerufen werden ({outcome}: {reason}).",
                    }
                )
            else:
                try:
                    events = json.loads(result.response.payload_json)
                    if not isinstance(events, list):
                        raise ValueError("Alice-Ereignisse müssen eine JSON-Liste sein.")
                    for event in events:
                        if not isinstance(event, dict):
                            raise ValueError("Alice-Ereignis muss ein JSON-Objekt sein.")
                        rule_id = event.get("ruleId")
                        explanation = event.get("explanation")
                        if not isinstance(rule_id, str) or not isinstance(explanation, str):
                            raise ValueError("Alice-Ereignis enthält ungültige Felder.")
                        entries.append(
                            {
                                "category": "Sicherheit",
                                "text": f"[{rule_id}] {explanation}",
                            }
                        )
                except (json.JSONDecodeError, ValueError, TypeError) as error:
                    entries.append(
                        {
                            "category": "Sicherheit",
                            "text": f"Sicherheitsstatus konnte nicht verarbeitet werden: {error}",
                        }
                    )

        if not entries:
            entries.append(
                {
                    "category": "Sicherheit",
                    "text": "Keine sicherheitsrelevanten Ereignisse seit dem letzten Bericht.",
                }
            )
        return {
            "generatedAt": datetime.now(timezone.utc).isoformat(),
            "entries": entries,
        }

    def _current_tone(self) -> str:
        stored = self._settings.get(MODULE_ID, {}).get("tone", "Sachlich")
        return stored if stored in {"Sachlich", "Freundlich"} else "Sachlich"

    def _set_tone(self, payload_json: str) -> dict[str, str]:
        payload = self._parse_object(payload_json, "alya.setTone")
        tone = payload.get("tone")
        if not isinstance(tone, str) or tone.casefold() not in _VALID_TONES:
            raise ValueError(
                f"Unbekannter Ton {tone!r}. Gültige Werte: Sachlich, Freundlich."
            )
        canonical_tone = _VALID_TONES[tone.casefold()]
        self._settings.setdefault(MODULE_ID, {})["tone"] = canonical_tone
        write_json_atomic(self._settings_path, self._settings)
        return {"tone": canonical_tone}

    @classmethod
    def _read_chat_messages(cls, payload_json: str) -> list[dict[str, str]]:
        payload = cls._parse_object(payload_json, "alya.chat")
        messages = payload.get("messages")
        if not isinstance(messages, list):
            raise ValueError("Chat-Payload muss ein messages-Array enthalten.")
        parsed: list[dict[str, str]] = []
        for item in messages:
            if not isinstance(item, dict):
                raise ValueError("Chat-Nachricht muss ein JSON-Objekt sein.")
            role = item.get("role")
            content = item.get("content")
            if role is None:
                role = ""
            if content is None:
                content = ""
            if not isinstance(role, str) or not isinstance(content, str):
                raise ValueError("Chat-Nachricht muss role und content als Text enthalten.")
            parsed.append({"role": role, "content": content})
        if not 1 <= len(parsed) <= 20:
            raise ValueError("Der Chat muss 1 bis 20 Nachrichten enthalten.")
        if any(message["role"] not in {"user", "assistant"} for message in parsed):
            raise ValueError("Ungültige oder zu lange Chat-Nachricht.")
        if (
            any(len(message["content"]) > _MAX_MESSAGE_LENGTH for message in parsed)
            or sum(len(message["content"]) for message in parsed) > _MAX_CONVERSATION_LENGTH
        ):
            raise ValueError("Der Chat-Verlauf überschreitet das erlaubte Größenlimit.")
        return parsed

    def _load_settings(self) -> dict[str, dict[str, str]]:
        if not self._settings_path.exists():
            return {}
        loaded = json.loads(self._settings_path.read_text(encoding="utf-8"))
        if not isinstance(loaded, dict):
            raise ValueError(f"Settings-Datei muss ein JSON-Objekt sein: {self._settings_path}")
        settings: dict[str, dict[str, str]] = {}
        for section_name, section in loaded.items():
            if not isinstance(section_name, str) or not isinstance(section, dict):
                raise ValueError(f"Ungültiger Settings-Abschnitt in {self._settings_path}")
            if any(
                not isinstance(key, str) or not isinstance(value, str)
                for key, value in section.items()
            ):
                raise ValueError(f"Ungültige Settings-Werte in {self._settings_path}")
            settings[section_name] = dict(section)
        return settings

    @staticmethod
    def _build_greeting(tone: str, now: datetime | None = None) -> str:
        hour = (now or datetime.now().astimezone()).hour
        if 5 <= hour < 11:
            greeting = "Guten Morgen"
        elif 11 <= hour < 18:
            greeting = "Guten Tag"
        elif 18 <= hour < 23:
            greeting = "Guten Abend"
        else:
            greeting = "Hallo"
        if tone == "Freundlich":
            return f"{greeting}! Schön, dass du wieder da bist."
        return f"{greeting}."

    @staticmethod
    def _parse_object(payload_json: str, message_type: str) -> dict[str, Any]:
        try:
            payload = json.loads(payload_json)
        except json.JSONDecodeError as error:
            raise ValueError(f"{message_type}-Payload enthält kein gültiges JSON.") from error
        if not isinstance(payload, dict):
            raise ValueError(f"{message_type}-Payload muss ein JSON-Objekt enthalten.")
        return payload
