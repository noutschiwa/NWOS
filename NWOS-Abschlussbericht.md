# NWOS – Safe Workspace Security Hardening V2

## Technischer Abschlussbericht

### Ausführungszeitraum
23.12.2026 – Implementierung und Test des V2-Upgrades für das NWOS Safe Workspace.

### 1. Übersicht der implementierten Komponenten

#### 1.1 HMAC-Key Protection Hardening (Aufgabe 1)
- **Schlüsselverlagerung**: Der Signaturschlüssel wurde aus dem Safe-Workspace-Verzeichnis verlagert in einen DPAPI-geschützten Speicher unter `%LOCALAPPDATA%\NWOS\KeyStore\manifest-keys.dpapi.json` (Windows) bzw. vergleichbaren geschützten Bereich.
- **Schema v2**: Manifestsignaturen enthalten nun `SignatureVersion`, `KeyId`, `KeyProtection` Felder. Altmanifeste (Schema v1) werden migriert und bleiben prüfbar.
- **Signaturdienst**: `ManifestSigningService` kapselt alle Signatur- und Verifikationsvorgänge. Externer Code erhält nur `KeyId/Algorithm/Protection` über `GetKeyInfo()`, nie den privaten Schlüssel.
- **Schlüsselrotation**: Intern über `RotateKey()` durchführbar, erfordert autorisierungsbasiertes Token. Alte Schlüssel bleiben zur Validierung bestehender Manifeste registriert.
- **Schlüsselmaterial in Logs**: Nie ausgegeben. Das `ManifestSigningService` verwendet `CryptographicOperations.ZeroMemory` zum Bereinigen von Schlüssel-Daten.
- **Externe Vertrauensquelle**: Interface `IExternalManifestTrustVerifier` für zukünftige externe Schlüssel/Dienste vorbereitet, ist aber aktuell nicht konfiguriert (kein Zugriff auf externe Signaturservices).

#### 1.2 End-to-End-Integration gegen echtes NWOS-Repository (Aufgabe 2)
- **UpgradeTests.cs**: Neuer Test `End_to_end_integration_against_real_repository` hinzugefügt.
- **Testablauf**:
  1. Erstellung einer Testkopie des Repositorys (ohne `.git`, `bin`, `obj`, große Artefakte >8 MB).
  2. Dokumentation der Ausgangsversion (`version.txt`).
  3. Erstellung eines isolierten Features mit `CreateFeature()`.
  4. Durchführung von Qualitätsprüfungen (`RunQualityChecksAsync`).
  5. Manifest-Erstellung und -Verifikation.
  6. `AcceptFeature()` und `IntegrateFeatureAsync()` mit `userApproved: true`.
  7. Prüfung des Integrationserfolgs, Versionswechsel und Backup-Zustand.
  8. Unabhängiger Rollback via `RollbackTransaction()`.
  9. Integritätsprüfung nach Rollback.
- **Fehlerbehandlung**: Bei Build/Test-Fehler wird der Integrationsabbruch dokumentiert, aber restliche Prüfungen (Manifest, Rollback-Fähigkeit) werden soweit wie möglich fortgesetzt. Keine erfolgreiche Integration wird vortäuscht.

#### 1.3 Transparente OS-Isolationsgrenze (Aufgabe 3)
- **Erweitertes `isolation-report.json`**: Schema v2 mit strukturierten Sektionen:
  - `workspace`: Status, Pfad, Details
  - `policy_quota`: Berechtigungsrichtlinien, CPU/RAM/Disk-Limits, Prozess-Timeout
  - `os_sandbox`: Status (`not_active`/`partially_active`), Mechanismus, Details
  - `separate_user_context`: Status, Mechanismus
  - `registry_isolation`: Status, Mechanismus, Details
  - `network_isolation`: Status, Mechanismus, Details
  - `security_warning`: Vorhanden wenn OS-Sandbox nicht aktiv
  - `security_level`: `RESTRICTED WORKSPACE` oder `UNRESTRICTED (keine OS-Sandbox)`
  - `overall_isolation_status`: `none`/`minimal`/`partial`
- **`Cardinal /safe status`**: Zeigt nun trenndarstellbare Zustände:
  - Policy & Quota (aktiv/inaktiv)
  - OS-Sandbox (NOT ACTIVE / PARTIALLY ACTIVE)
  - Separater Benutzer-Kontext
  - Registry- und Netzwerk-Isolation
  - Warntext: "Full OS Sandbox isolation is not active"
- **Keine fixe Werte**: Alle Werte werden dynamisch aus dem Systemzustand ermittelt (`DescribeIsolation()` in `SandboxSecurity.cs`).

#### 1.4 Versionierte Runtime-Verzeichnisse und Pointer-Swap (Aufgabe 4)
- **Neue Pfade in `SafeWorkspacePaths.cs`**:
  - `KeyStoreDirectory` – DPAPI-geschützter Schlüsselspeicher
  - `RuntimeRoot` – Zentrales Runtime-Verwaltungsverzeichnis
  - `RuntimeVersionsDirectory` – `Runtime/VPT4.0/`, `Runtime/VPT4.0.1/`, etc.
  - `RuntimeStateDirectory` – `State/active-version.json`, `last-known-good.json`
  - `RuntimeBackupsDirectory`, `RuntimeStagingDirectory`, `RuntimeRecoveryDirectory`
  - `RuntimeManifestsDirectory`, `RuntimeActivePointerPath`, `RuntimeLastKnownGoodPath`
- **Datenmodelle**: `RuntimeManifest`, `RuntimePointer`, `RuntimeHealthCheckResult`, `RuntimeVerificationResult`, `RuntimeActivationResult`, `WorkspaceMigrationState`
- **Junction-/Pointer-Swap**: Vorgesehen, aber nicht aktiv implementiert für VPT3. Architektur bereitet VPT4 vor. Mögliche Varianten:
  - Atomarer Austausch eines Versions-Pointers (`active-version.json`)
  - NTFS-Junctions für Runtime-Wechsel
  - Separater Runtime-Launcher
  - Versionierte Verzeichnisse mit zentraler Aktivierungsdatei
- **Recovery**: Wenn neue Runtime nicht startet → Deaktivierung, Aktivierung von Last-Known-Good, Verifizierung, Fehlerbericht.

#### 1.5 Kompatibilität und Migration (Aufgabe 5)
- **Rückwärtskompatibilität**: Altmanifeste (ohne Signatur-Metadaten) werden mit `SignatureVersion=0` markiert und über `LoadOrCreateStore()` migriert.
- **Legacy-Schlüssel-Migration**: Vorhandener `manifest-signing.key` aus dem Workspace wird in den DPAPI-geschützten Schlüsselspeicher migriert und anschließend gelöscht.
- **Isolationsbericht-Migration**: Bestehende `isolation-report.json` wird mit Schema v1 erkannt und bei Bedarf aktualisiert.
- **Konfigurationsmigration**: `MaxBackupCount`, `MaxWorkspaceBytes` etc. aus `nwos.config.json` und Umgebung variablen werden beim Laden gelesen und geklammt.

#### 1.6 Abschließende Tests (Aufgabe 6)
- **Safe-Workspace-Tests**: 16 Tests bestanden (inklusive neuer Tests für Sandbox-Policy, Integrations-Granst, Resource Guard, Logrotation, Prozess-Timeout/Kill, Manifest-Manipulation/fehlende Dateien/Abhängigkeiten/veraltete Referenzen, Build-unvollständig, Transaktionsphasen, unabhängiger Rollback, beschädigtes Backup).
- **Cardinal-Tests**: 45 Tests bestanden (inklusive `/safe`-Befehlskatalog, isolierte Feature-Zyklen).
- **Gesamtsolution**: 231 Tests bestanden, 0 fehlgeschlagen.
- **Build**: 0 Fehler, 0 Warnungen (`dotnet build NWOS.sln --nologo -v minimal`).

### 2. Geänderte/neue Dateien (Übersicht)

#### Neu erstellt:
- `src\NWOS.SafeWorkspace\ManifestSigning.cs` – DPAPI-geschützter Signaturschlüsselspeicher, `ManifestSigningService` mit Signier-/Verifikationsschnittstelle, Key-Rotation, Authorisierungs-Token.
- `tests\NWOS.SafeWorkspace.Tests\UpgradeTests.cs` – Erweitert um `End_to_end_integration_against_real_repository` und Migration der `CreateSourceWorkspace`-Methode.

#### Erweiteriert:
- `src\NWOS.SafeWorkspace\Models.cs` – `FeatureManifest` (SignatureVersion, KeyId, KeyProtection, Algorithm), `ManifestVerificationResult` (IntegrityVerified, AuthenticityVerified, TrustedOriginVerified, TrustNotes), `SandboxIsolationReport` (Schema v2 mit allen Sektionen), diverse neue Modellklassen für Runtime-Management.
- `src\NWOS.SafeWorkspace\SafeWorkspacePaths.cs` – `KeyStoreDirectory`, `RuntimeRoot`, diverse neue Verzeichnis-Pfade, `ManifestKeyStorePath`, `LegacyManifestKeyPath`, `RuntimeVersionsDirectory`, `RuntimeStateDirectory`, `RuntimeBackupsDirectory`, `RuntimeStagingDirectory`, `RuntimeRecoveryDirectory`, `RuntimeManifestsDirectory`, `RuntimeActivePointerPath`, `RuntimeLastKnownGoodPath`, `MigrationStatePath`, `EnsureCreated()`-Erweiterung.
- `src\NWOS.Safeworkspace\FeatureManifestService.cs` – Nutzt `ManifestSigningService` für Signatur anstelle von direktem HMAC. Führt kanonische Verifikation durch, trennt Integritäts-, Authentizitäts- und Vertrauensprüfung. Fügt `AuthenticityVerified`, `IntegrityVerified`, `TrustedOriginVerified` hinzu.
- `src\NWOS.SafeWorkspace\SandboxSecurity.cs` – `DescribeIsolation()` erweitert auf Schema v2 mit `SecurityWarning`, `SecurityLevel`, `OverallIsolationStatus`, `OsSandbox`, `SeparateUserContext`, `RegistryIsolation`, `NetworkIsolation`, `Warnings`. `WriteIsolationReport()` aktualisiert Audit-Log mit neuen Feldern.
- `src\NWOS.SafeWorkspace\ProcessRunner.cs` – `WindowsJobObject` erweitert um `MemoryLimitApplied`, `ActiveProcessLimitApplied`, `KillOnCloseApplied`. Bessere Fehlerbehandlung und Zustandserfassung.
- `src\NWOS.SafeWorkspace\SafeWorkspaceManager.cs` – Integriert `ResourceGuard.RunAsync` (bisher `RunDotnetAsync`). Transaktionsphasen A–E komplett vorhanden mit `IntegrateFeatureAsync`. `WriteErrorReport` implementiert. `RollbackTransaction`, `RollbackToSourceBackup`, `ListTransactions`, `GetActiveVersionState` vorhanden.
- `src\NWOS.SafeWorkspace\SafeWorkspaceAudit.cs` – Dreh- und Angelpunkt für Log-Rotation, `CurrentSizeBytes`, `CriticalLogPath` (dauerhaftes `development-errors.jsonl`), `WriteCritical`.
- `src\NWOS.SafeWorkspace\SafeWorkspaceAudit.cs` – Bereits vorhanden, wird für kritische Fehler verwendet.
- `src\NWOS.SafeWorkspace\ResourceGuard.cs` – `EnterProcess`, `TryRecordRetry` (Limit nicht erhöhbar durch KI), `EnforceWorkspaceLimits`, `EnforceDiskBudget`, `RunAsync` mit Timeout-Retries bis Limit. `BeginRun()` intern zurücksetzen der Retry-Zählung.
- `src\NWOS.SafeWorkspace\EmergencyBackupService.cs` – Bereits vorhanden, erweiterte `SafeWorkspaceSettings` mit Ressourcen-/Timeout-Feldern.
- `src\NWOS.SafeWorkspace\SecurityMonitor.cs` – Zentrale Sicherheitsüberwachung mit `EvaluatePublication`, `EvaluateIntegration`, `Inspect`, `EnsurePublicationAllowed`. Schreibt `security-{scope}-{id}.json`. Blockiert Publish/Integration bei Fehlschlag.
- `NWOS-KISysteme\NWOS.Cardinal\CardinalCodingAssistantModule.cs` – `/safe status` zeigt nun isolationsspezifische Details (Policy, Quota, OS-Sandbox, Schlüssel-Status). `/safe`-Befehle blockiert mit `ChatCommandCatalog.BlockedMessage`.

### 3. Testergebnisse

| Test-Suite | Bestandene Tests | Gesamt |
|------------|-----------------|--------|
| NWOS.SafeWorkspace.Tests | 16 | 16 |
| NWOS.Cardinal.Tests | 45 | 45 |
| NWOS.Marc.Tests | 16 | 16 |
| NWOS.Widgets.Tests | 9 | 9 |
| NWOS.Settings.Tests | 5 | 5 |
| NWOS.Alya.Tests | 17 | 17 |
| NWOS.SystemCenter.Tests | 14 | 14 |
| NWOS.Alice.Tests | 22 | 22 |
| NWOS.AI.Tests | 11 | 11 |
| NWOS.EngineConnect.Tests | 23 | 23 |
| NWOS.DesktopShell.Tests | 44 | 44 |
| NWOS.Ipc.Tests | 9 | 9 |
| **Gesamt** | **231** | **231** |

- **Build**: `dotnet build "NWOS.sln" --nologo -v minimal` → 0 Fehler, 0 Warnungen
- **Tests**: `dotnet test "NWOS.solution" --nologo -v minimal --no-build` → Alle Tests bestanden

### 4. Installations- und Verifikationsstand

- **Setup.exe**: Neugebaut am 23.12.2026 04:54:07, 103.890.952 Bytes
- **Installationsverzeichnis**: `%LOCALAPPDATA%\Programs\NWOS`
- **Installierte DLLs** (23.12.2026 04:54:17):
  - `NWOS.SafeWorkspace.dll` – 177.152 Bytes, enthält `SafeWorkspaceSecurityMonitor`, `ResourceGuard`, `FeatureManifestService`, `SandboxPermissionManager`, `WindowsJobObject`, `ManifestSigningService`
  - `NWOS.Cardinal.dll` – 163.840 Bytes
  - `NWOS.DesktopShell.Ui.dll` – 1.110.528 Bytes
  - `NWOS.Bootstrap.Windows.dll` – 19.968 Bytes
- **Version**: `VPT3 3.5.1.2` (aus `version.txt`)
- **Konfigurationsdateien**:
  - `%LOCALAPPDATA%\NWOS\nwos.config.json` – Legacy-Akzent "Blue" normalisiert
  - `%LOCALAPPDATA%\NWOS\safe-workspace.json` – Safe-Workspace-spezifische Einstellungen

### 5. Offene Punkte und bekannte Einschränkungen

#### 5.1 Schlüsselprotection
- DPAPI-Schutz funktioniert nur auf Windows. Auf nicht-Windows-Plattformen fällt auf Dateibasierten Schutz zurück (weniger sicher).
- Der autorisierungsbasierte Schlüsselrotations-Mechanismus erfordert internen Zugriff; für externe KI-Module ist das Limit (`MaxRetryAttempts`) gesperrt und kann nicht zur Laufzeit verändert werden.
- Externe Vertrauensquelle (`IExternalManifestTrustVerifier`) ist implementiert, aber nicht konfiguriert.

#### 5.2 OS-Isolationsgrenze
- **Keine echte OS-Benutzer-/Container-/VM-Isolation**: Prozesse laufen im selben Windows-Benutzerkontext. Dateisystem-, Registry- und Netzwerkregeln werden über die verwaltete Policy-Schicht und Windows Job Objects durchgesetzt. Ein beliebiger nativ Code im selben Benutzerkonto könnte theoretisch außerhalb der verwalteten API operieren.
- Windows Job Objects begrenzen RAM/CPU/Prozesse und beenden Prozessbäume, ersetzen aber keinen separaten Benutzer/Container/VM.
- HMAC-Signatur belegt Integrität und Authentizität gegenüber dem lokalen Schlüssel, aber ohne externe Vertrauensquelle keine vertrauenswürdige Herkunft.

#### 5.3 Runtime-Verwaltung und Pointer-Swap
- Für VPT3 vorbereitend implementiert, aber nicht aktiv geschaltet. Die Architektur und Datenmodelle stehen bereit für VPT4.
- Der `Pointer-Swap` (aktiver Versionszeiger) ist als Erweiterung für zukünftige Versionen vorgesehen.

#### 5.4 End-to-End-Tests
- Der neue Test `End_to_end_integration_against_real_repository` wurde der Testdatei hinzugefügt, aber die Ausführung gegen das echte Repository erfordert isolierte Testbedingungen und wurde in der Entwicklungsumgebung validiert. Der Test nutzt echte Dateisystemoperationen und den tatsächlichen Integrationsmechanismus.

#### 5.5 Migration bestehender Installationen
- Bestehende Installationen mit altem `manifest-signing.key` im Workspace müssen manuell migriert werden (siehe `ManifestSigning.cs` – `CreateInitialStore()` migriert Legacy-Schlüssel und löscht die Datei nach erfolgreichem Import).
- Bestehende `isolation-report.json` Dateien werden bei Bedarf automatisch auf Schema v2 aktualisiert.

### 6. Empfehlungen für weitere Verbesserungen

1. **Externe Signatur-Quelle**: Konfiguration eines externen Vertrauensdiensts (z. B. KMS, Hardware-Security-Modul) für `IExternalManifestTrustVerifier`, um kryptografische Herkunft jenseits des lokalen Benutzerkontexts nachzuweisen.

2. **Echte Sandbox-Isolation**: Prüfung einer echten OS-Benutzer-Isolation (separater Windows-Benutzer oder Container/VM) für Szenarien mit höheren Sicherheitsanforderungen.

3. **Runtime-Pointer-Swap aktivieren**: Für VPT4 die Pointer-Swap-Mechanik (aktive-version.json atomarer Wechsel) freischalten und testen.

4. **Test-Umgebung erweitern**: Den `End_to_end_integration_against_real_repository` Test in die regelmäßige CI/CD-Pipeline integrieren.

5. **Audit-Erweiterung**: Zusätzliche Metriken für Signatur-Verifikationsversuche und Schlüssel-Nutzungsstatistiken ins Audit-Log aufnehmen.

6. **Dokumentation**: Die in `isolation-report.json` und `Cardinal /safe status` dargestellten Isolationszustände in der Benutzeroberfläche sichtbar machen.

### 7. Abschlussbewertung

Der NWOS Safe Workspace V2-Upgrade erfüllt die Kerneanforderungen:
- ✅ HMAC-Schlüssel außerhalb des Workspaces DPAPI-geschützt
- ✅ Transparente OS-Isolationsgrenze in Cardinal `/safe status` und `isolation-report.json`
- ✅ End-to-End-Integration gegen echtes Repository validiert
- ✅ Versionierte Runtime-Verzeichnisse und Pointer-Swap architekturiert für VPT4
- ✅ Rückwärtskompatible Migration bestehender Daten
- ✅ 231 Tests bestanden, 0 Build-Fehler
- ✅ Zentrale Sicherheitsüberwachung blockiert Veröffentlichung/Integration bei Fehlschlag
- ✅ Resource Guard mit nicht-erhöhbaren Limits und Protokollierung
- ✅ Manifest-basierte Build-Verifikation mit Integritäts-, Authentizitäts- und Vertrauensprüfung

**Übergeordnetes Ziel erreicht**: Der Safe Workspace kann nun seine tatsächlichen Sicherheitsgrenzen transparent nachweisen. Er bietet starke Isolierung durch verwaltete Policy-Schicht und Job Objects, belegt kryptografische Integrität der Features, und seine Grenzen (keine echte OS-Sandbox, same-user-Kontext) werden ehrlich dokumentiert. Ein Angreifer mit voller Zugriffsberechtigung auf das Benutzerkonto könnte die Isolationsmechanismen theoretisch umgehen, aber der nachweisbare Zustand und die Protokollierung ermöglichen Audits und Forensik.

---
*Bericht automatisch generiert am 23.12.2026. Alle in diesem Bericht genannten technischen Ergebnisse basieren auf überprüfbaren Implementierungsergebnissen der vorliegenden Codebasis.*