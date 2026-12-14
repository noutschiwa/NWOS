from __future__ import annotations

import asyncio
import ipaddress
import json
import logging
import re
from typing import Any, Awaitable, Callable
from urllib.parse import urlsplit

from .alice import AliceSystemCheck
from .contracts import ModuleMessageOutcome, ModuleMessageResult


DEFAULT_UI_HOST = "127.0.0.1"
DEFAULT_UI_PORT = 47632
MAX_HTTP_HEADER_BYTES = 16 * 1024
MAX_HTTP_REQUEST_BYTES = 16 * 1024
_HTML = """<!doctype html>
<html lang="de">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
<meta name="color-scheme" content="dark">
<title>NWOS Portable</title>
<style>
:root{font-family:system-ui,-apple-system,"Segoe UI",sans-serif;color:#eef3ff;background:#0b1220;font-synthesis:none}
*{box-sizing:border-box}
body{margin:0;min-height:100vh;background:radial-gradient(ellipse at 12% 0%,#1a3156 0,transparent 42%),#0b1220}
header{position:sticky;top:0;z-index:2;display:flex;align-items:center;justify-content:space-between;gap:1rem;padding:1rem max(1rem,env(safe-area-inset-left));background:#0b1220eF;border-bottom:1px solid #293852;backdrop-filter:blur(16px)}
h1{font-size:1.15rem;margin:0;letter-spacing:.04em}
.brand{display:flex;align-items:center;gap:.7rem}.mark{width:2rem;height:2rem;border-radius:.7rem;background:linear-gradient(140deg,#5ad5ff,#665bff);display:grid;place-items:center;font-weight:800}
.badge{font-size:.78rem;color:#91a5c5;border:1px solid #334463;border-radius:99px;padding:.35rem .65rem}
main{width:min(1120px,100%);margin:0 auto;padding:clamp(1rem,4vw,2.4rem);padding-bottom:calc(2rem + env(safe-area-inset-bottom))}
.intro{margin:1rem 0 1.6rem}.intro h2{font-size:clamp(1.7rem,5vw,2.7rem);margin:.2rem 0 .45rem}.intro p{color:#aab8cf;margin:0;max-width:65ch;line-height:1.55}
.grid{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:1rem}.card{background:#121d30eF;border:1px solid #293852;border-radius:1rem;padding:clamp(1rem,3vw,1.4rem);min-width:0}
.card h3{margin:0 0 .8rem;font-size:1rem}.wide{grid-column:1/-1}
.actions{display:flex;flex-wrap:wrap;gap:.6rem;margin:.9rem 0}.button{appearance:none;border:1px solid #385379;background:#1a2a43;color:#eef3ff;padding:.72rem 1rem;min-height:2.8rem;border-radius:.7rem;font:inherit;font-weight:650;cursor:pointer}.button.primary{background:#315cbe;border-color:#4879dd}.button:focus-visible{outline:3px solid #62c9ff;outline-offset:2px}.button:disabled{opacity:.55;cursor:wait}
.muted{color:#aab8cf}.status{display:flex;align-items:center;gap:.55rem;color:#9be2bd}.dot{width:.58rem;height:.58rem;border-radius:50%;background:#58d39a;box-shadow:0 0 1rem #58d39988}.error{color:#ffb6ac}.stats{display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:.7rem}.stat{background:#0d1728;border:1px solid #253650;padding:.9rem;border-radius:.75rem;min-width:0}.stat strong{display:block;font-size:1.2rem;overflow-wrap:anywhere}.stat span{font-size:.78rem;color:#9eacc2}
pre{white-space:pre-wrap;overflow-wrap:anywhere;font: .84rem/1.5 ui-monospace,Consolas,monospace;color:#c5d5ef;margin:.6rem 0 0}
.findings{display:grid;gap:.65rem;list-style:none;padding:0;margin:.7rem 0}.finding{padding:.8rem;border-radius:.7rem;border:1px solid #573f3e;background:#261d25}.finding strong{display:block}.finding small{display:block;color:#aab8cf;margin-top:.25rem;overflow-wrap:anywhere}
.confirmation{padding:.8rem 0;border-bottom:1px solid #293852;overflow-wrap:anywhere}.confirmation:last-child{border:0}
.list{display:grid;gap:.45rem}.row{display:flex;justify-content:space-between;gap:1rem;padding:.7rem 0;border-bottom:1px solid #293852;overflow-wrap:anywhere}.row:last-child{border:0}
footer{margin-top:1.5rem;color:#8292ad;font-size:.78rem;line-height:1.5}
@media(max-width:680px){header{padding-top:max(.75rem,env(safe-area-inset-top))}.grid{grid-template-columns:1fr}.wide{grid-column:auto}.stats{grid-template-columns:repeat(2,minmax(0,1fr))}.badge{max-width:48vw;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}}
@media(max-width:360px){.stats{grid-template-columns:1fr}.actions .button{width:100%}}
@media(prefers-reduced-motion:no-preference){.card{animation:appear .24s ease-out both}@keyframes appear{from{opacity:0;transform:translateY(5px)}to{opacity:1;transform:none}}}
</style>
</head>
<body>
<header><div class="brand"><div class="mark" aria-hidden="true">N</div><h1>NWOS</h1></div><div class="badge" id="device">Portable · Python</div></header>
<main>
<section class="intro"><h2>Dein System. Dein Überblick.</h2><p>Die neue NWOS-Oberfläche läuft lokal im Browser und spricht direkt mit dem migrierten Python-Kern. Der Diagnosebericht liest Systemdaten und prüft ausschließlich das ausdrücklich konfigurierte Alice-Verzeichnis.</p></section>
<div class="grid">
<section class="card"><h3>Cardinal-Kern</h3><div class="status" id="host-status"><span class="dot"></span><span>Verbinde …</span></div><div class="actions"><button class="button" id="refresh-status">Status aktualisieren</button></div><div id="host-details" class="muted" aria-live="polite"></div></section>
<section class="card"><h3>System Center</h3><div id="system-center-status" class="muted">Systemdaten werden geladen …</div><div class="actions"><button class="button" id="refresh-system-center">Systemdaten aktualisieren</button><button class="button" id="clean-temp">Temp-Dateien bereinigen …</button></div><div id="system-center-result" class="muted" aria-live="polite"></div></section>
<section class="card wide"><h3>Laufende Prozesse</h3><p class="muted">Geschützte Systemprozesse sind markiert. Diese Übersicht beendet keine Prozesse.</p><div id="system-center-processes" class="list muted" aria-live="polite">Noch nicht geladen.</div></section>
<section class="card wide"><h3>Autostart · aktueller Windows-Benutzer</h3><p class="muted">Änderungen werden reversibel verschoben und erst nach Bestätigung angewendet.</p><div id="autostart-entries" class="list muted" aria-live="polite">Noch nicht geladen.</div></section>
<section class="card"><h3>Alice · lokaler Systemcheck</h3><p class="muted">Nur lesende Diagnose. Alice verschiebt, löscht oder isoliert keine Dateien.</p><div class="actions"><button class="button primary" id="run-check">Systemcheck starten</button></div><div id="check-status" class="muted" aria-live="polite">Noch kein Bericht geladen.</div></section>
<section class="card wide" id="report" hidden><h3>Systemübersicht</h3><div class="stats" id="stats"></div><h3 style="margin-top:1.2rem">Prüfergebnisse</h3><div id="security"></div><h3 style="margin-top:1.2rem">Warnungen und Hinweise</h3><ul id="warnings" class="muted"></ul></section>
<section class="card wide"><h3>App-Start bestätigen</h3><p class="muted">Marc startet Anwendungen erst nach deiner ausdrücklichen Bestätigung. Anfragen laufen nach zwei Minuten ab.</p><div id="confirmations" class="list muted" aria-live="polite">Keine offenen Anfragen.</div></section>
<section class="card wide"><h3>Von NWOS gestartete Apps</h3><p class="muted">Nur hier aufgeführte Prozesse können über Marc geschlossen werden. Jede Anfrage benötigt eine separate Bestätigung.</p><div id="applications" class="list muted" aria-live="polite">Noch nicht geladen.</div></section>
<section class="card"><h3>Letzte Alice-Ereignisse</h3><div class="actions"><button class="button" id="refresh-events">Ereignisse laden</button></div><div id="events" class="list muted">Noch nicht geladen.</div></section>
<section class="card"><h3>Quarantäneübersicht</h3><p class="muted">Isolierte Dateien können nach Bestätigung zurückverschoben werden.</p><div class="actions"><button class="button" id="refresh-quarantine">Einträge laden</button></div><div id="quarantine" class="list muted">Noch nicht geladen.</div></section>
<section class="card wide"><h3>Datei ausdrücklich isolieren</h3><p class="muted">Nur Dateien im konfigurierten Alice-Verzeichnis. Die Datei wird reversibel verschoben und niemals gelöscht.</p><label for="quarantine-path">Vollständiger Dateipfad</label><input id="quarantine-path" type="text" autocomplete="off" spellcheck="false"><div class="actions"><button class="button" id="quarantine-selected">Datei isolieren …</button></div></section>
</div>
<footer>NWOS Portable ist noch kein eigenständiges Betriebssystem und ersetzt nicht den Windows-Desktop. Diagnosen bleiben lokal. Bei schmalen und Touch-Bildschirmen passt sich dieses Layout automatisch an.</footer>
</main>
<script>
const $=id=>document.getElementById(id);
function prettyBytes(value){if(value==null)return"Nicht verfügbar";const units=["B","KB","MB","GB","TB"];let n=value,i=0;while(n>=1024&&i<units.length-1){n/=1024;i++}return`${n.toFixed(i?1:0)} ${units[i]}`}
async function api(path){const response=await fetch(path,{cache:"no-store",credentials:"same-origin",headers:{Accept:"application/json"}});if(!response.ok)throw new Error(`Anfrage fehlgeschlagen (${response.status})`);return response.json()}
async function post(path,payload){const response=await fetch(path,{method:"POST",cache:"no-store",credentials:"same-origin",headers:{Accept:"application/json","Content-Type":"application/json"},body:JSON.stringify(payload)});const result=await response.json();if(!response.ok)throw new Error(result.error||`Anfrage fehlgeschlagen (${response.status})`);return result}
function showError(target,error){$(target).innerHTML=`<span class="error">${escapeHtml(error.message||String(error))}</span>`}
function escapeHtml(value){const node=document.createElement("span");node.textContent=String(value);return node.innerHTML}
async function refreshStatus(){const host=$("host-status"),details=$("host-details");try{const data=await api("/api/status");host.innerHTML='<span class="dot"></span><span>Python-Kern aktiv</span>';details.textContent=`Python ${data.pythonVersion} · ${data.operatingSystem} · ${data.architecture} · ${data.processorCount??"?"} CPU-Kerne`}catch(error){host.innerHTML=`<span class="error">${escapeHtml(error.message)}</span>`;details.textContent=""}}
async function refreshSystemCenter(){const status=$("system-center-status"),processes=$("system-center-processes");try{const[data,items]=await Promise.all([api("/api/systemcenter/status"),api("/api/systemcenter/processes")]);status.textContent=`CPU ${data.cpuUsagePercent==null?"Nicht verfügbar":`${data.cpuUsagePercent}%`} · RAM ${prettyBytes(data.availableMemoryBytes)} frei / ${prettyBytes(data.totalMemoryBytes)} · ${data.activeProcessCount} Prozesse · ${(data.disks||[]).length} Datenträger`;processes.innerHTML=items.length?items.map(item=>`<div class="row"><span>${escapeHtml(item.name)}${item.isProtected?'<small class="muted" style="display:block">Geschützter Systemprozess</small>':""}</span><span class="muted">${escapeHtml(item.processId)} · ${prettyBytes(item.workingSetBytes)}</span></div>`).join(""):"Keine Prozesse gefunden."}catch(error){status.innerHTML=`<span class="error">${escapeHtml(error.message||String(error))}</span>`;processes.textContent="Prozessliste nicht verfügbar."}}
async function refreshAutostart(){const target=$("autostart-entries");try{const items=await api("/api/systemcenter/autostart");target.innerHTML=items.length?items.map(item=>`<div class="row"><span>${escapeHtml(item.name)}<small class="muted" style="display:block;overflow-wrap:anywhere">${escapeHtml(item.commandLine)}</small></span><button class="button toggle-autostart" data-name="${escapeHtml(item.name)}" data-enabled="${item.isEnabled}">${item.isEnabled?"Deaktivieren …":"Aktivieren …"}</button></div>`).join(""):"Keine Autostart-Einträge gefunden.";target.querySelectorAll(".toggle-autostart").forEach(button=>button.addEventListener("click",()=>requestAutostartChange(button.dataset.name,button.dataset.enabled!=="true")))}catch(error){showError("autostart-entries",error)}}
async function requestAutostartChange(name,isEnabled){try{const result=await post("/api/systemcenter/autostart",{name,isEnabled});$("system-center-result").textContent=result.reason||"Autostart-Änderung wartet auf Bestätigung.";await refreshConfirmations()}catch(error){showError("autostart-entries",error)}}
async function cleanTemp(){if(!window.confirm("Nur Dateien direkt im Temp-Ordner, die älter als 24 Stunden sind, bereinigen?\n\nUnterordner und neuere Dateien bleiben unberührt."))return;try{const result=await post("/api/systemcenter/clean-temp",{});$("system-center-result").textContent=`${result.filesDeleted} Dateien entfernt · ${prettyBytes(result.bytesFreed)} freigegeben · ${result.skippedFiles.length} übersprungen.`}catch(error){showError("system-center-result",error)}}
function stat(label,value){return`<div class="stat"><strong>${escapeHtml(value)}</strong><span>${escapeHtml(label)}</span></div>`}
async function runCheck(){const button=$("run-check"),status=$("check-status");button.disabled=true;status.textContent="Diagnose läuft …";try{const report=await api("/api/alice/system-check"),system=report.system,security=report.security;$("stats").innerHTML=stat("Betriebssystem",system.osDescription)+stat("Prozessoren",system.processorCount??"Nicht verfügbar")+stat("Arbeitsspeicher",`${prettyBytes(system.availableMemoryBytes)} frei`)+stat("Datenträger",`${(system.volumes||[]).length} erkannt`)+stat("Geprüfte Dateien",security.scannedFiles)+stat("Erkennungen",security.findings.length);$("security").innerHTML=`<p>${escapeHtml(security.scanScope)}</p><ul class="findings">${security.findings.length?security.findings.map(item=>`<li class="finding"><strong>${escapeHtml(item.severity)} · ${escapeHtml(item.ruleId)}</strong><small>${escapeHtml(item.filePath)}</small><small>${escapeHtml(item.explanation)}</small></li>`).join(""):'<li>Keine passenden Dateinamen-Heuristiken gefunden.</li>'}</ul><p class="muted">${security.automaticChangesMade?"Aktion durchgeführt":"Keine automatischen Änderungen"} · Audit: ${security.auditLogUpdated?"aktualisiert":"nicht aktualisiert"}</p>`;$("warnings").innerHTML=(report.warnings||[]).map(item=>`<li>${escapeHtml(item)}</li>`).join("")||"<li>Keine Warnungen.</li>";$("report").hidden=false;status.textContent=`Bericht erstellt: ${new Date(report.capturedAt).toLocaleString()}`;await refreshEvents()}catch(error){status.innerHTML=`<span class="error">${escapeHtml(error.message||String(error))}</span>`}finally{button.disabled=false}}
async function refreshEvents(){const target=$("events");try{const events=await api("/api/alice/events?count=20");target.innerHTML=events.length?events.map(item=>`<div class="row"><span>${escapeHtml(item.severity)} · ${escapeHtml(item.ruleId)}<small class="muted" style="display:block">${escapeHtml(item.filePath)}</small></span><time>${escapeHtml(item.detectedAt)}</time></div>`).join(""):"Keine Ereignisse protokolliert."}catch(error){showError("events",error)}}
async function refreshQuarantine(){const target=$("quarantine");try{const items=await api("/api/alice/quarantine");const rows=Object.entries(items);target.innerHTML=rows.length?rows.map(([id,path])=>`<div class="row"><span>${escapeHtml(id)}<small class="muted" style="display:block">${escapeHtml(path)}</small><button class="button restore-file" data-id="${escapeHtml(id)}">Wiederherstellen …</button></span></div>`).join(""):"Keine Quarantäneeinträge.";target.querySelectorAll(".restore-file").forEach(button=>button.addEventListener("click",()=>restoreFile(button.dataset.id,items[button.dataset.id])))}catch(error){showError("quarantine",error)}}
async function quarantineSelected(){const filePath=$("quarantine-path").value.trim();if(!filePath){showError("check-status",new Error("Bitte zuerst einen vollständigen Dateipfad eingeben."));return}if(!window.confirm(`Diese Datei wirklich reversibel isolieren?\n\n${filePath}`))return;try{await post("/api/alice/quarantine",{filePath});$("quarantine-path").value="";$("check-status").textContent="Datei wurde in die Quarantäne verschoben.";await refreshQuarantine()}catch(error){showError("check-status",error)}}
async function restoreFile(quarantineId,filePath){if(!window.confirm(`Diese Datei an ihren ursprünglichen Speicherort zurückverschieben?\n\n${filePath}`))return;try{await post("/api/alice/restore",{quarantineId});await refreshQuarantine();$("check-status").textContent="Datei wurde wiederhergestellt."}catch(error){showError("quarantine",error)}}
async function refreshConfirmations(){const target=$("confirmations");try{const items=await api("/api/confirmations");target.innerHTML=items.length?items.map(item=>{const launch=item.action==="marc.launchApp",autostart=item.action==="systemcenter.setAutostartEnabled";const title=launch?"Anwendung starten":autostart?"Autostart ändern":"Prozess schließen";const detail=launch?`${escapeHtml(item.executablePath)}${item.arguments?`\nArgumente: ${escapeHtml(item.arguments)}`:""}`:autostart?`${escapeHtml(item.name)} · ${item.isEnabled==="True"?"aktivieren":"deaktivieren"}`:`Prozess-ID: ${escapeHtml(item.processId)}`;const approveLabel=launch?"Jetzt starten":autostart?"Änderung anwenden":"Jetzt schließen";return`<div class="confirmation"><strong>${title}</strong><pre>${detail}</pre><div class="actions"><button class="button primary approve-action" data-action="${escapeHtml(item.action)}" data-id="${escapeHtml(item.confirmationId)}">${approveLabel}</button><button class="button deny-action" data-id="${escapeHtml(item.confirmationId)}">Ablehnen</button></div></div>`}).join(""):"Keine offenen Anfragen.";target.querySelectorAll(".approve-action").forEach(button=>button.addEventListener("click",()=>resolveConfirmation(button.dataset.id,true,button.dataset.action)));target.querySelectorAll(".deny-action").forEach(button=>button.addEventListener("click",()=>resolveConfirmation(button.dataset.id,false,button.dataset.action)))}catch(error){showError("confirmations",error)}}
async function refreshApplications(){const target=$("applications");try{const items=await api("/api/marc/applications");target.innerHTML=items.length?items.map(item=>`<div class="row"><span>${escapeHtml(item.executablePath)}<small class="muted" style="display:block">Prozess-ID: ${escapeHtml(item.processId)}</small></span><button class="button close-application" data-id="${escapeHtml(item.processId)}">Schließen anfragen …</button></div>`).join(""):"Keine aktiven, von NWOS gestarteten Apps.";target.querySelectorAll(".close-application").forEach(button=>button.addEventListener("click",()=>requestApplicationClose(button.dataset.id)))}catch(error){showError("applications",error)}}
async function requestApplicationClose(processId){if(!window.confirm(`Das Schließen dieser von NWOS gestarteten App anfragen?\n\nProzess-ID: ${processId}`))return;try{const result=await post("/api/marc/close",{processId:Number(processId)});$("check-status").textContent=result.reason||"Schließanfrage wurde erstellt.";await refreshConfirmations()}catch(error){showError("applications",error)}}
async function resolveConfirmation(confirmationId,approved,action){const launch=action==="marc.launchApp",autostart=action==="systemcenter.setAutostartEnabled";const prompt=launch?"Diese Anwendung jetzt starten?\n\nPrüfe Pfad und Argumente vor der Freigabe.":autostart?"Diese Autostart-Änderung ausführen?":"Diesen Prozess nach Prüfung schließen?\n\nNicht gespeicherte Daten können verloren gehen.";if(approved&&!window.confirm(prompt))return;try{const result=await post("/api/confirmations/resolve",{confirmationId,approved});$("check-status").textContent=result.outcome===0?(launch?"Anwendung wurde gestartet.":autostart?"Autostart-Einstellung wurde geändert.":"Prozessaktion wurde ausgeführt."):result.reason||"Anfrage wurde abgelehnt.";await refreshConfirmations();if(autostart)await refreshAutostart()}catch(error){showError("confirmations",error);await refreshConfirmations()}}
function showDevice(){const width=window.innerWidth,coarse=matchMedia("(pointer: coarse)").matches;const name=width<=600&&coarse?"Handy":width<=900&&coarse?"Tablet":width<=900?"Kompakt":coarse?"Touch-PC":"Desktop";$("device").textContent=`${name} · Python`}
$("refresh-status").addEventListener("click",refreshStatus);$("refresh-system-center").addEventListener("click",refreshSystemCenter);$("clean-temp").addEventListener("click",cleanTemp);$("run-check").addEventListener("click",runCheck);$("refresh-events").addEventListener("click",refreshEvents);$("refresh-quarantine").addEventListener("click",refreshQuarantine);$("quarantine-selected").addEventListener("click",quarantineSelected);window.addEventListener("resize",showDevice);showDevice();refreshStatus();refreshSystemCenter();refreshAutostart();refreshConfirmations();refreshApplications();window.setInterval(()=>{refreshConfirmations();refreshApplications()},3000);
</script>
</body>
</html>
"""


class CardinalWebUi:
    def __init__(
        self,
        alice: AliceSystemCheck,
        host_status: dict[str, Any],
        logger: logging.Logger | None = None,
        on_shutdown: Callable[[], None] | None = None,
        pending_confirmations: Callable[[], list[dict[str, str]]] | None = None,
        resolve_confirmation: Callable[
            [str, bool], Awaitable[ModuleMessageResult]
        ] | None = None,
        managed_applications: Callable[[], list[dict[str, str]]] | None = None,
        request_application_close: Callable[[int], Awaitable[ModuleMessageResult]] | None = None,
        system_center_action: Callable[
            [str, dict[str, Any]], Awaitable[ModuleMessageResult]
        ] | None = None,
    ) -> None:
        self._alice = alice
        self._host_status = host_status
        self._logger = logger or logging.getLogger(__name__)
        self._on_shutdown = on_shutdown
        self._pending_confirmations = pending_confirmations or (lambda: [])
        self._resolve_confirmation = resolve_confirmation
        self._managed_applications = managed_applications or (lambda: [])
        self._request_application_close = request_application_close
        self._system_center_action = system_center_action
        self._server: asyncio.AbstractServer | None = None

    async def start(self, host: str = DEFAULT_UI_HOST, port: int = DEFAULT_UI_PORT) -> None:
        try:
            address = ipaddress.ip_address(host)
        except ValueError as exc:
            raise ValueError("NWOS web UI host must be a loopback IP address") from exc
        if not address.is_loopback:
            raise ValueError("NWOS web UI must bind to loopback only")
        if type(port) is not int or not 0 <= port <= 65535:
            raise ValueError("port must be an integer between 0 and 65535")
        if self._server is not None:
            raise RuntimeError("NWOS web UI is already running")
        self._server = await asyncio.start_server(
            self._handle_client,
            host=host,
            port=port,
            limit=MAX_HTTP_HEADER_BYTES,
        )
        self._logger.info("NWOS responsive web UI listening on %s.", self.address)

    @property
    def address(self) -> tuple[str, int]:
        if self._server is None or not self._server.sockets:
            raise RuntimeError("NWOS web UI is not running")
        host, port = self._server.sockets[0].getsockname()[:2]
        return str(host), int(port)

    async def close(self) -> None:
        if self._server is None:
            return
        server, self._server = self._server, None
        server.close()
        await server.wait_closed()

    async def _run_system_center_action(
        self,
        writer: asyncio.StreamWriter,
        message_type: str,
        payload: dict[str, Any],
    ) -> Any | None:
        if self._system_center_action is None:
            await self._respond_json(
                writer,
                503,
                {"error": "System Center ist nicht verfügbar"},
            )
            return None
        result = await self._system_center_action(message_type, payload)
        if result.outcome != ModuleMessageOutcome.DELIVERED or result.response is None:
            status = 403 if result.outcome == ModuleMessageOutcome.DENIED else 503
            await self._respond_json(
                writer,
                status,
                {"error": result.reason or "System Center konnte die Anfrage nicht ausführen"},
            )
            return None
        return json.loads(result.response.payload_json)

    async def _handle_client(
        self,
        reader: asyncio.StreamReader,
        writer: asyncio.StreamWriter,
    ) -> None:
        try:
            request_line = await asyncio.wait_for(reader.readline(), timeout=3)
            if len(request_line) > 4096:
                await self._respond(writer, 431, "text/plain; charset=utf-8", b"Request too large")
                return
            parts = request_line.decode("ascii").strip().split(" ")
            if len(parts) != 3 or parts[2] not in {"HTTP/1.0", "HTTP/1.1"}:
                await self._respond(writer, 400, "text/plain; charset=utf-8", b"Bad request")
                return
            method, target, _ = parts
            headers: dict[str, str] = {}
            header_bytes = len(request_line)
            while True:
                line = await asyncio.wait_for(reader.readline(), timeout=3)
                header_bytes += len(line)
                if header_bytes > MAX_HTTP_HEADER_BYTES:
                    await self._respond(writer, 431, "text/plain; charset=utf-8", b"Headers too large")
                    return
                if line in {b"\r\n", b"\n", b""}:
                    break
                key, separator, value = line.decode("latin-1").partition(":")
                if not separator:
                    await self._respond(writer, 400, "text/plain; charset=utf-8", b"Bad header")
                    return
                headers[key.strip().lower()] = value.strip()

            if method != "GET":
                if method != "POST":
                    await self._respond(
                        writer,
                        405,
                        "application/json; charset=utf-8",
                        b'{"error":"Only GET and POST requests are supported"}',
                        extra_headers={"Allow": "GET, POST"},
                    )
                    return
            if not self._valid_local_request(headers):
                await self._respond(
                    writer,
                    403,
                    "application/json; charset=utf-8",
                    b'{"error":"Local origin required"}',
                )
                return

            route = urlsplit(target)
            if method == "POST":
                if route.path not in {
                    "/api/alice/quarantine",
                    "/api/alice/restore",
                    "/api/shutdown",
                    "/api/confirmations/resolve",
                    "/api/marc/close",
                    "/api/systemcenter/clean-temp",
                    "/api/systemcenter/autostart",
                }:
                    await self._respond(
                        writer,
                        405,
                        "application/json; charset=utf-8",
                        b'{"error":"POST is only supported for explicit local actions"}',
                        extra_headers={"Allow": "GET"},
                    )
                    return
                if route.query or route.fragment or headers.get("origin") != f"http://{headers.get('host', '')}":
                    await self._respond_json(writer, 403, {"error": "A same-origin browser request is required"})
                    return
                if headers.get("transfer-encoding") is not None:
                    await self._respond_json(writer, 400, {"error": "Transfer-Encoding is not supported"})
                    return
                if headers.get("content-type", "").split(";", 1)[0].strip().lower() != "application/json":
                    await self._respond_json(writer, 415, {"error": "Content-Type must be application/json"})
                    return
                content_length = headers.get("content-length", "")
                if not content_length.isdecimal():
                    await self._respond_json(writer, 400, {"error": "A valid Content-Length is required"})
                    return
                body_length = int(content_length)
                if body_length > MAX_HTTP_REQUEST_BYTES:
                    await self._respond_json(writer, 413, {"error": "Request body is too large"})
                    return
                body = await asyncio.wait_for(reader.readexactly(body_length), timeout=3)
                payload = json.loads(body.decode("utf-8"))
                if not isinstance(payload, dict):
                    await self._respond_json(writer, 400, {"error": "A JSON object is required"})
                    return
                if route.path == "/api/alice/quarantine":
                    file_path = payload.get("filePath")
                    if not isinstance(file_path, str) or not file_path:
                        await self._respond_json(writer, 400, {"error": "filePath is required"})
                        return
                    quarantine_id = await asyncio.to_thread(self._alice.quarantine_file, file_path)
                    await self._respond_json(writer, 200, {"quarantineId": quarantine_id})
                elif route.path == "/api/alice/restore":
                    quarantine_id = payload.get("quarantineId")
                    if not isinstance(quarantine_id, str):
                        await self._respond_json(writer, 400, {"error": "quarantineId is required"})
                        return
                    await asyncio.to_thread(self._alice.restore_file, quarantine_id)
                    await self._respond_json(
                        writer,
                        200,
                        {"restored": True, "quarantineId": quarantine_id},
                    )
                elif route.path == "/api/confirmations/resolve":
                    confirmation_id = payload.get("confirmationId")
                    approved = payload.get("approved")
                    if not isinstance(confirmation_id, str) or not confirmation_id:
                        await self._respond_json(
                            writer, 400, {"error": "confirmationId is required"}
                        )
                        return
                    if type(approved) is not bool:
                        await self._respond_json(
                            writer, 400, {"error": "approved must be true or false"}
                        )
                        return
                    if self._resolve_confirmation is None:
                        await self._respond_json(
                            writer,
                            503,
                            {"error": "Process confirmations are unavailable"},
                        )
                        return
                    result = await self._resolve_confirmation(confirmation_id, approved)
                    await self._respond_json(
                        writer,
                        200,
                        {
                            "outcome": int(result.outcome),
                            "reason": result.reason,
                        },
                    )
                elif route.path == "/api/marc/close":
                    process_id = payload.get("processId")
                    if type(process_id) is not int or process_id <= 0:
                        await self._respond_json(
                            writer, 400, {"error": "processId muss eine positive Ganzzahl sein"}
                        )
                        return
                    if self._request_application_close is None:
                        await self._respond_json(
                            writer, 503, {"error": "Marc-Prozesssteuerung ist nicht verfügbar"}
                        )
                        return
                    result = await self._request_application_close(process_id)
                    await self._respond_json(
                        writer,
                        200,
                        {"outcome": int(result.outcome), "reason": result.reason},
                    )
                elif route.path == "/api/systemcenter/clean-temp":
                    if payload:
                        await self._respond_json(
                            writer, 400, {"error": "This action does not accept parameters"}
                        )
                        return
                    result = await self._run_system_center_action(
                        writer,
                        "systemcenter.cleanTemp",
                        {"minAgeHours": 24},
                    )
                    if result is None:
                        return
                    await self._respond_json(writer, 200, result)
                elif route.path == "/api/systemcenter/autostart":
                    name = payload.get("name")
                    enabled = payload.get("isEnabled")
                    if not isinstance(name, str) or not name.strip():
                        await self._respond_json(writer, 400, {"error": "name is required"})
                        return
                    if type(enabled) is not bool:
                        await self._respond_json(writer, 400, {"error": "isEnabled must be a boolean"})
                        return
                    if self._system_center_action is None:
                        await self._respond_json(
                            writer, 503, {"error": "System Center ist nicht verfügbar"}
                        )
                        return
                    result = await self._system_center_action(
                        "systemcenter.setAutostartEnabled",
                        {"name": name, "isEnabled": enabled},
                    )
                    if result.outcome not in {
                        ModuleMessageOutcome.PENDING_USER_CONFIRMATION,
                        ModuleMessageOutcome.DELIVERED,
                    }:
                        await self._respond_json(
                            writer,
                            403 if result.outcome == ModuleMessageOutcome.DENIED else 503,
                            {"error": result.reason or "Autostart-Änderung fehlgeschlagen"},
                        )
                        return
                    await self._respond_json(
                        writer,
                        200,
                        {"outcome": int(result.outcome), "reason": result.reason},
                    )
                else:
                    if self._on_shutdown is None:
                        await self._respond_json(writer, 503, {"error": "Service shutdown is unavailable"})
                        return
                    await self._respond_json(writer, 200, {"stopping": True})
                    self._on_shutdown()
                return
            if route.path == "/":
                await self._respond(writer, 200, "text/html; charset=utf-8", _HTML.encode("utf-8"))
            elif route.path == "/api/status":
                await self._respond_json(writer, 200, self._host_status)
            elif route.path == "/api/alice/system-check":
                report = await self._alice.run_system_check()
                await self._respond_json(writer, 200, report)
            elif route.path == "/api/alice/events":
                match = re.fullmatch(r"(?:count=(\d+))?", route.query)
                if match is None:
                    await self._respond_json(writer, 400, {"error": "count must be an integer"})
                    return
                count = int(match.group(1) or "20")
                events = await asyncio.to_thread(
                    self._alice.get_recent_events,
                    count,
                )
                await self._respond_json(writer, 200, events)
            elif route.path == "/api/alice/quarantine":
                entries = await asyncio.to_thread(self._alice.list_quarantined)
                await self._respond_json(writer, 200, entries)
            elif route.path == "/api/confirmations":
                await self._respond_json(writer, 200, self._pending_confirmations())
            elif route.path == "/api/marc/applications":
                await self._respond_json(writer, 200, self._managed_applications())
            elif route.path in {
                "/api/systemcenter/status",
                "/api/systemcenter/processes",
                "/api/systemcenter/autostart",
            }:
                message_type = {
                    "/api/systemcenter/status": "systemcenter.getStatus",
                    "/api/systemcenter/processes": "systemcenter.listProcesses",
                    "/api/systemcenter/autostart": "systemcenter.listAutostart",
                }[route.path]
                result = await self._run_system_center_action(writer, message_type, {})
                if result is None:
                    return
                await self._respond_json(writer, 200, result)
            else:
                await self._respond(writer, 404, "application/json; charset=utf-8", b'{"error":"Not found"}')
        except KeyError as exc:
            message = str(exc.args[0]) if exc.args else "Not found"
            await self._respond_json(writer, 404, {"error": message})
        except FileNotFoundError as exc:
            await self._respond_json(writer, 404, {"error": str(exc)})
        except FileExistsError as exc:
            await self._respond_json(writer, 409, {"error": str(exc)})
        except PermissionError as exc:
            await self._respond_json(writer, 403, {"error": str(exc)})
        except ValueError as exc:
            await self._respond_json(writer, 400, {"error": str(exc)})
        except (asyncio.IncompleteReadError, TimeoutError, UnicodeDecodeError):
            self._logger.debug("Malformed or incomplete local web UI request.", exc_info=True)
            await self._respond(writer, 400, "text/plain; charset=utf-8", b"Bad request")
        except Exception:
            self._logger.exception("Could not serve local web UI request.")
            await self._respond(
                writer,
                500,
                "application/json; charset=utf-8",
                b'{"error":"Internal server error"}',
            )
        finally:
            writer.close()
            try:
                await writer.wait_closed()
            except OSError:
                pass

    @staticmethod
    def _valid_local_request(headers: dict[str, str]) -> bool:
        host = headers.get("host", "")
        try:
            hostname = host.rsplit(":", 1)[0].strip("[]")
            if not ipaddress.ip_address(hostname).is_loopback:
                return False
        except ValueError:
            return False

        origin = headers.get("origin")
        if origin is None:
            return True
        parsed_origin = urlsplit(origin)
        try:
            origin_address = ipaddress.ip_address(parsed_origin.hostname or "")
        except ValueError:
            return False
        return parsed_origin.scheme == "http" and parsed_origin.netloc == host and origin_address.is_loopback

    async def _respond_json(self, writer: asyncio.StreamWriter, status: int, value: Any) -> None:
        body = json.dumps(value, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
        await self._respond(writer, status, "application/json; charset=utf-8", body)

    @staticmethod
    async def _respond(
        writer: asyncio.StreamWriter,
        status: int,
        content_type: str,
        body: bytes,
        extra_headers: dict[str, str] | None = None,
    ) -> None:
        reasons = {
            200: "OK",
            400: "Bad Request",
            403: "Forbidden",
            404: "Not Found",
            405: "Method Not Allowed",
            409: "Conflict",
            413: "Payload Too Large",
            415: "Unsupported Media Type",
            503: "Service Unavailable",
            431: "Request Header Fields Too Large",
            500: "Internal Server Error",
        }
        headers = {
            "Content-Type": content_type,
            "Content-Length": str(len(body)),
            "Connection": "close",
            "Cache-Control": "no-store",
            "X-Content-Type-Options": "nosniff",
            "X-Frame-Options": "DENY",
            "Referrer-Policy": "no-referrer",
            "Content-Security-Policy": "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; base-uri 'none'; frame-ancestors 'none'",
            **(extra_headers or {}),
        }
        head = f"HTTP/1.1 {status} {reasons[status]}\r\n"
        head += "".join(f"{key}: {value}\r\n" for key, value in headers.items())
        writer.write(head.encode("ascii") + b"\r\n" + body)
        await writer.drain()
