# Architektur- & Phasenplan: Agent Card Modularisierung & Plugs-System

> [!NOTE]
> **Phase-0-Triage:** `[TRIAGE: MULTI-AGENT]` (Architect -> phasenweise Programmer <-> Reviewer -> Merger -> Branch Cleaner).  
> **Status:** `REVISED_AFTER_ARCHITECT_REVIEW` (alle 4 Blockierungspunkte des Architect-Reviews aus [.agents/specs/ARCHITECT_REVIEW_phase_1.md](file:///C:/Users/ESCEHA/.gemini/antigravity/worktrees/CanvasWindowComposer/agent_card_plugs_refactoring/.agents/specs/ARCHITECT_REVIEW_phase_1.md) vollständig eingearbeitet).
> **Phase-1-Implementierungsfreigabe:** Commit `54819363681a2b0b308a1139de607e91191feec8` ist mit der nativen Baseline-Ausnahme und der Ablageentscheidung gemäß §1.5 architektonisch freigegeben.
> **Phase-2-Planungsfreigabe:** [APPROVED für isolierte Implementierung](ARCHITECT_REVIEW_phase_2.md) auf `agent_card_plugs_refactoring` ab Merge `357a8b10fd8a138e6f4e07614a1d0ecd8cd082ab`.
> **Phase-3-Planungsfreigabe:** [APPROVED für isolierte Implementierung](ARCHITECT_REVIEW_phase_3.md) auf `agent_card_plugs_refactoring` ab Merge `dc54e52dc838fe531b734e9766626a8b1676c559`.
> **Phase-3-Implementierungsfreigabe:** Commit `56bc12fa2f5ce5ac8142e936266ebae8a9815b64` ist mit der nativen Baseline-Ausnahme in §3.4 zum Merge nach `agent_card_plugs_refactoring` freigegeben.
> **Phase-4-Planungsfreigabe:** [APPROVED für isolierte Implementierung](ARCHITECT_REVIEW_phase_4.md) auf `agent_card_plugs_refactoring` ab Merge `f9f09b8aab44deffaa9360cac9aba7e6e245a4ec`.

---

## 1. Architekturanalyse & Modularisierungsentscheid

**Ergebnis der Bestandsaufnahme & des Architect-Reviews:**  
Vor der Implementierung der Plugs ist eine saubere Modularisierung der Agent Card in **Phase 1** zwingend erforderlich:

1. **Entflechtung von [OverviewManager.Missions.cs](file:///C:/Users/ESCEHA/.gemini/antigravity/worktrees/CanvasWindowComposer/agent_card_plugs_refactoring/Source/Overlays/Overview/OverviewManager.Missions.cs) (828 Zeilen):**
   Auslagerung aller reinen Card-Operationen (Karten-Query, Hit-Testing, Profilwechsel, Größenskalierung, Subagent-Spawning) in einen fokussierten `AgentCardController`. `OverviewManager` behält die bestehenden Methoden als Adapter bei, um bestehende Host- und Test-Aufrufer nicht zu brechen. Der Host behält die exklusive Hoheit über Win32/WPF-Fenster, Dialoge, Kontextmenüs, Session-Polling, Kameraflüge und Terminal-Overlays.
2. **Kollisionsfreies Layout & Behebung des bestehenden DPI-Bugs:**
   - **DPI-Bugfix:** `OverviewManager.Tools.Pointer` liefert Monitor-Pixel aus WinForms, während `TryHandleAgentCardClick` diese bisher fälschlicherweise direkt mit DIP-Rechtecken verglich. Künftig erfolgt die einheitliche Konvertierung über `pointer.View.LocalToDip(pointer.Position)`.
   - Das Zahnrad liegt in Phase 2 als 24×24-DIP-Eckplakette bei `(card.Left - 6, card.Top - 16)`. So bleibt es außerhalb der Avatar-Fläche bei unveränderter Geometrie der bestehenden Steuerelemente.
   - Trennung in `AgentCardChromeRenderer` (Card-Body), `AgentSatellitePillRenderer` (Pill), `AgentPlugRenderer` (Sockets, Tooltips), `AgentCableRenderer` (Astroneer-Physik) und `AgentPlugNodeRenderer` (Satelliten-Elemente & SIM-Trays).
   - Anbindung von `HasAnimatedContent` an aktive Aus-/Einfahr- und Federzustände. Die produktiven Monitor-Pässe verwenden den seit Phase 2 gemeinsamen Animationstimer des `OverviewManager`.
3. **Typisiertes, immutables Datenmodell auf [CanvasAnnotation](file:///C:/Users/ESCEHA/.gemini/antigravity/worktrees/CanvasWindowComposer/agent_card_plugs_refactoring/Modules/CanvasView/Annotations.cs):**
   Statt flacher Einzelfelder erhält `CanvasAnnotation` ein einzelnes, optionales Value-Record `AgentCardPlugsState? AgentPlugs`. Voll abwärtskompatibel zu bestehenden Version-1-`annotations.json`-Dateien (`JsonIgnoreCondition.WhenWritingNull`). Defensive Kopie und definierte Value-Equality verhindern ungewollte Undo-/History-Mutationen.

---

## 2. Definierte Design-Beschlüsse (Abnahme der Verfeinerungsrunde)

| Aspekt | Getroffene Entscheidung | Technische Umsetzung |
| :--- | :--- | :--- |
| **Karten-Andocken (SIM-Tray)** | Textkarte wird wie eine SIM-Karte in den Rahmen eingelegt und fährt beim Einklappen mit ein. Im ausgefahrenen Zustand lässt sie sich bearbeiten und auswerfen. | `AgentPlugSlotState.DockedTextCardId` steuert die freie Canvas-Sichtbarkeit. Die Kachel zeigt eine Vorschau. Ein Klick öffnet den bestehenden Texteditor, und Eject platziert die Karte wieder frei neben der Kachel. |
| **Kardinalität pro Slot** | Genau **1 Textkarte** pro Kachel (1:1). Vorbereitet für künftige multimodale Slots (z. B. Bilder, Sound). | `AgentPlugSlotState` hält genau eine `DockedTextCardId`, das Datenmodell und die Kachel-UI sind jedoch als Liste von Slot-Kanälen für spätere Modaliäten erweiterbar. |
| **Kontext-Wahl (Dual)** | Entweder Textkarte einlegen **ODER** frei platzierbarer Radius mit einstellbarem Zentrum. | Der Kontext-Satellit bietet beides: SIM-Kachel für Notizkarte + Lupen-Button. Im Radius-Modal kann sowohl der **Mittelpunkt frei verschoben** als auch der **Radius per Wheel/Pfeiltasten** skaliert werden. |
| **Kontext-Gültigkeit** | Der erfasste Kontext bleibt **eingefroren**, bis am Radius-Modal eine Neuwahl getriggert wird. | Bei Bestätigung des Radius-Modals wird der Snapshot (`AgentContextSnapshot`) erzeugt und serialisiert im Slot hinterlegt. Ein Verschieben der Karte oder Ändern umgebender Notizen ändert den Snapshot erst bei erneuter Bestätigung. |
| **Radius-Sichtbarkeit** | **Nur bei Hover** über dem Notizbrett/Lupe oder solange die Plugs **gerade ausgefahren** sind. | Verhindert visuelles Clutter auf dem Canvas; im Ruhezustand ist der Kreis unsichtbar. |
| **Kabel-Kardinalität** | **1 Kabel** pro Plug-Typ (1:1). | Jeder der 4 Plugs spawnt genau ein Kabel und ein Satelliten-Element. Elemente wandern beim Bewegen der Agent Card mit (`RelativeOffset`), Kabel schwingen per Federphysik nach. |
| **Zahnrad & Satellite-Pill** | **Eckplakette** links oben (`X - 6, Y - 16` DIPs). Gear und Pill falten die Plug-Ansicht ein. | Bei `Height <= 60` in World-Units wird `Expanded = false` mit der Größenänderung übernommen. Ab Phase 3 ziehen Kabel und Satelliten visuell ein und behalten ihre Deployment-Daten. Eine Rückgabe per Drag setzt den jeweiligen Slot auf `Deployed = false`. |
| **Laufende Session** | Bei laufender Session wird bei Plug-Änderungen ein **Nachsenden angeboten**. | Wenn `IsAgentSessionLive == true` und sich Plugs/Kontext ändern, blendet die Karte ein dezentes Aktions-Pill ein (*„Kontext geändert · An Agenten nachsenden“*), das den neuen Gesamt-Prompt via `HerdrSessions.SendPrompt` ins Live-Terminal schickt. |

---

## 3. Ziel-Architektur

```mermaid
flowchart TD
    subgraph CanvasView["Modules/CanvasView/AgentCards (Pure Logic & Tests)"]
        Models["AgentPlugModels & AgentCardPlugsState (Immutable)"]
        Registry["AgentPlugRegistry (Role, Context, Brain, Rules)"]
        Layout["AgentCardLayout (Shared World/DIP Geometry)"]
        Physics["AgentCablePhysics (Catenary + Spring/Verlet)"]
        Anim["AgentPlugAnimationState (Clockwise / Reverse Stagger)"]
        Tool["AgentPlugCanvasTool (ICanvasTool)"]
        Extractor["AgentContextExtractor (Radius + Center -> Snapshot)"]
    end

    subgraph OverviewUI["Source/Overlays/Overview (WPF & Host)"]
        Controller["AgentCardController (Query, Hit-Test, Sizing, Subagents)"]
        Layer["MissionCardLayer / AgentCardLayer (IOverviewAnnotationLayer)"]
        CardDraw["AgentCardChromeRenderer & AgentSatellitePillRenderer"]
        PlugDraw["AgentPlugRenderer, CableRenderer, NodeRenderer (SIM Tray)"]
        RadiusUI["AgentContextRadiusOverlay & Input Guard"]
    end

    subgraph AiLayer["Source/Ai"]
        Assembler["AgentPromptAssembler"]
        BrainPort["IKnowledgeBrainProvider (Null-Stub in Phase 5/6)"]
        Herdr["HerdrSessions (Live Send & Prompt)"]
    end

    Models --> Layout
    Registry --> Layout
    Models --> Physics
    Models --> Anim
    Layout --> Tool
    Tool --> Controller
    Controller --> Models
    Controller --> Extractor
    Layer --> CardDraw
    Layer --> PlugDraw
    Layer --> RadiusUI
    Physics --> PlugDraw
    Anim --> PlugDraw
    Controller --> Assembler
    Extractor --> Assembler
    BrainPort --> Assembler
    Assembler --> Herdr
```

---

## 4. Phasenplan im Detail

### Phase 1: Agent Card Refactoring & Plug-Fundament

#### 1.1 Controller Ownership & Host-Adapter
- **Neues Modul:** `Source/Overlays/Overview/AgentCardController.cs`
  - **Abhängigkeiten:** `Func<AnnotationDocument?> getDocument`, `Func<Guid> getDesktop`, `Func<OverviewMode> getMode`, `Func<bool> isStartupIntroActive`, `Func<Guid, Guid?, IReadOnlyList<CanvasRect>> getObstacles`, `Func<CanvasAnnotation, CanvasRect?> getContainerZone`, `IAgentSessionManager sessionManager`.
  - **Methoden & Verträge:**
    - `IEnumerable<MissionAgentCard> QueryCards()`: Filtert strikt nach aktuellem Desktop, `CurrentMode == OverviewMode.Zooming`, `!IsStartupIntroActive`, `!item.InInventory` und `MissionAgentCard.IsCard(item)`.
    - `MissionAgentCard? HitCard(CanvasPointer pointer)`:
      - Filtert zuerst auf projizierte Mindestgröße (`bounds.Width >= 6 && bounds.Height >= 4` in DIPs), damit gecullte Karten keine Klicks konsumieren.
      - Prüft dann in World-Koordinaten (`CanvasSelection.Contains(c.Bounds, pointer.World)`), liefert das oberste Element (`LastOrDefault`).
    - `bool TryHandleControlClick(CanvasPointer pointer, MissionAgentCard card, Action onProfileCycle, Action onSessionToggle, Action onDrawerToggle, Action onDelete, Action onFolderChange)`:
      - **Kompakte Pille:** Bei `card.Bounds.Height <= 60` (in World-Units) löst ein Klick auf die Pille sofort die Vergrößerung (`ExpandAgentCard`) aus.
      - **DPI-Fix:** Wandelt `pointer.Position` über `pointer.View.LocalToDip(pointer.Position)` in DIPs um und gleicht mit den sichtbaren `AgentCardLayout`-Rechtecken ab.
    - `void CycleAgentProfile(Guid cardId)`:
      - Nutzt `sessionManager.SupportedAgents` zur Ermittlung des Folgeprofils.
      - Aktualisiert Standard-Titel (`"AI agent"` oder bisheriger Profil-`DisplayName`), belässt individuelle Titel unverändert.
    - `void SetAgentProfile(Guid cardId, string roleId)`: Für das Kontextmenü; ändert ausschließlich `AgentRole`.
    - `void ExpandAgentCard(Guid cardId)`:
      - Schließt bestehende Obstacles (`getObstacles(desktopId, cardId)`) und `getContainerZone(card)` ein; prüft ob `280×140` in-place passt, andernfalls Neuplatzierung via `SubagentPlacementPlanner.PlanPlacement`.
    - `void CollapseAgentCard(Guid cardId, Action? closeTerminalOverlay = null)`:
      - **Reihenfolge:** Schließt und unregistriert zuerst das Terminal-Overlay (`closeTerminalOverlay?.Invoke()`), bevor die Karten-Bounds auf `CompactPillWidth × CompactPillHeight` verkleinert werden.
    - `CanvasAnnotation SpawnSubagent(Guid parentCardId, string name, string? profileId, string? worktreeFolder)`:
      - Schließt den Parent bei der Obstacle-Prüfung aus (`getObstacles(desktopId, parentCardId)`), erbt Rolle/Folder und platziert via `SubagentPlacementPlanner`.
- **Host-Adapter ([OverviewManager.Missions.cs](file:///C:/Users/ESCEHA/.gemini/antigravity/worktrees/CanvasWindowComposer/agent_card_plugs_refactoring/Source/Overlays/Overview/OverviewManager.Missions.cs)):**
  - Instanziiert `_agentCardController = new AgentCardController(...)`.
  - Behält alle bisherigen öffentlichen/internen Methoden als schlanke Einzeiler-Adapter (`MissionCards()`, `HitMissionCard()`, `CycleAgentProfile()`, `ToggleAgentCardSize()`, `ExpandAgentCard()`, `CollapseAgentCard()`, `SpawnSubagent()`).
  - Host behält die Hoheit über Dialoge (`FolderBrowserDialog`, `PromptConfirmationDialog`), Menüs (`AgentCardContextMenuBuilder`), Terminal-Overlays (`AgentTerminalOverlayWindow`), Session-Polling (`_missionStatusTimer`), Kameraflüge (`ExpandAndFlyToAgentCard`) und fordert nach Controller-Änderungen `ReconcileVisuals()` / `_visualFrames.Request()` an.

#### 1.2 Version-1 Persistenz- & Validierungsvertrag
- **Neues Modul:** `Modules/CanvasView/AgentCards/AgentPlugModels.cs`
  - `enum AgentPlugKind { Role, Context, KnowledgeBrain, Rules }`
  - `sealed record AgentPlugSlotState(AgentPlugKind Kind, bool Deployed, CanvasPoint RelativeOffset, Guid? DockedTextCardId = null, CanvasPoint? ContextCenter = null, double? ContextRadius = null, string? SelectedBrainId = null)`:
    - Alle Werte strikt immutable; `RelativeOffset` und `ContextCenter` müssen endliche Koordinaten aufweisen (`double.IsFinite`).
  - `sealed record AgentCardPlugsState(bool Expanded = false, ImmutableArray<AgentPlugSlotState>? Slots = null) : IEquatable<AgentCardPlugsState>`:
    - Defensive Kopie bei Konstruktion (`slots?.ToImmutableArray()`).
    - **Reihenfolge-unabhängige Value-Equality:** Zwei Instanzen sind gleich, wenn `Expanded` übereinstimmt und die Slots (unabhängig von ihrer Reihenfolge im Array) nach `Kind` übereinstimmen.
    - Passender Hash-Code; No-Op-Edits mit unabhängig konstruierten, inhaltsgleichen Werten verändern `AnnotationDocument.Revision` nicht.
- **Änderungen in [Modules/CanvasView/Annotations.cs](file:///C:/Users/ESCEHA/.gemini/antigravity/worktrees/CanvasWindowComposer/agent_card_plugs_refactoring/Modules/CanvasView/Annotations.cs):**
  - Optionales Property auf `CanvasAnnotation`:
    ```csharp
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AgentCardPlugsState? AgentPlugs { get; init; }
    ```
  - **Strenge Validierung in `AnnotationDocument.Validate`:**
    - Falls `AgentPlugs != null`:
      - **Owner-Check:** Muss exakt dem Card-Prädikat entsprechen (`item.AgentTaskId.Length != 0 && item.AgentRole.Length != 0 && item.Kind != AnnotationKind.Arrow && !item.InBackground`). Validierte Inventory-Karten dürfen den Zustand behalten.
      - **Slot-Integrität:** Maximal 4 Slots; kein Slot darf `null` sein; `Kind` muss ein definierter `AgentPlugKind`-Enumwert sein; jeder `AgentPlugKind` darf höchstens einmal vorkommen.
      - **Koordinaten & Grenzen:** `RelativeOffset` muss endlich sein (`double.IsFinite`). `ContextCenter` (falls gesetzt) muss endlich sein; `ContextRadius` (falls gesetzt) muss positiv, endlich und `<= 100000` sein.
  - **Abwärtskompatibilität:**
    - Fehlt `AgentPlugs` in einer Version-1-`annotations.json`, deserialisiert es als `null`.
    - Ist `AgentPlugs == null`, wird das Feld beim Speichern nicht emittiert (`WhenWritingNull`), sodass bestehende Dateien in ihrer originalen Form erhalten bleiben.
    - Backup-Wiederherstellung (`.bak`) in `AnnotationPersistence` bleibt unberührt.

#### 1.3 Geteilter Layout-Vertrag & Überlappungsfreie Geometrie
- **Neues Modul:** `Source/Overlays/Overview/AgentCardLayout.cs`
  - Definiert die geteilte DIP-Geometrie für Rendering und Hit-Testing mit **strikt disjunkten Sichtbarkeitsregeln**:
    - **Mindestgröße für Steuerelemente (`HasCardControls`):** `card.Width >= 160 && card.Height >= 50` (unterhalb dieser Größe wird nur der Mini-Titel gerendert).
    - **Obere Steuerleiste (Höhe 26 DIPs, Y = card.Y + 10):**
      - `AvatarRect`: `(card.X + 10, card.Y + 10, 26, 26)`
      - `CloseRect`: `(card.Right - 30, card.Y + 12, 20, 20)`
      - `PlayStopRect`: `(card.Right - 82, card.Y + 11, 48, 22)`
      - `TitleRect`: `(card.X + 42, card.Y + 12, Math.Max(10, card.Right - 90 - (card.X + 42)), 20)` (bleibt disjunkt links von Start/Stop).
    - **Telemetry-Zeile:** Zeichnet/aktiv nur bei `card.Height >= 75`:
      - `TelemetryRect`: `(card.X + 10, card.Y + 42, Math.Min(248, card.Width - 20), 24)` (rein informativ, fängt keine Klicks ab).
    - **Environment-Zeile:** Zeichnet/klickbar nur bei `card.Height >= 105`:
      - `EnvironmentRect`: `(card.X + 10, card.Y + 72, Math.Min(card.Width - 20, 256), 22)`.
    - **Terminal-Drawer:** Nur bei `card.Height >= 180`:
      - `TerminalDrawerRect`: `(card.X + 10, card.Y + 102, Math.Max(20, card.Width - 20), Math.Max(10, card.Height - 146))`.
    - **Console-Toggle-Button (Unten-Leiste):** Nur gezeichnet/klickbar bei voller Kartenhöhe `card.Height >= 135`:
      - `ConsoleToggleRect`: `(card.X + 10, card.Bottom - 34, Math.Max(20, card.Width - 20), 26)`.
      - Bei reduzierter Höhe (`Height < 135`) wird der Toggle ausgeblendet, wodurch Überschneidungen mit oberen Controls mathematisch ausgeschlossen sind.
  - **Separierte World-Geometrie für Terminal:** `AgentTerminalOverlayWindow` nutzt weiterhin die bewährte World-Space-Berechnung `TerminalDrawerRect(CanvasRect card)`.
- **Neue Renderer:**
  - `Source/Overlays/Overview/AgentCardChromeRenderer.cs`: Zeichnet die disjunkte Steuerleiste, Telemetry-Pill, Environment-Pill und Terminal/Toggle.
  - `Source/Overlays/Overview/AgentSatellitePillRenderer.cs`: Zeichnet Satellite-Pill bei World-Height `<= 60`.
- **MissionCardLayer:** Projiziert jede Karte einmalig via `context.View.WorldToDip(card.Bounds)` und delegiert an den passenden Renderer.

#### 1.4 Verifikation Phase 1
- **Unit-Tests (`Category!=Native*`):**
  - `AnnotationPersistenceTests`: Laden von Legacy-Dateien ohne `AgentPlugs`, Roundtrip mit gefülltem `AgentCardPlugsState`, ungültige Slots werfen `ArgumentException`, Backup-Wiederherstellung intakt.
  - `AgentCardControllerTests`: QueryCards filtert Desktop und Intro sauber; Profile-Cycling vs. Menü-Auswahl; Expand/Collapse-Obstacle-Prüfung; DPI-konvertiertes Hit-Testing.
  - `AgentCardChromeRendererTests`: STA-Zeichentests für volle Karte, kompakte Pille und Mini-Vorschau; Disjointness der sichtbaren Control-Rechtecke.
- **Gesamttestlauf unter Mutex:**
  ```powershell
  dotnet restore CanvasDesktop.slnx --locked-mode
  dotnet build CanvasDesktop.slnx -c Release --no-restore
  powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -NoBuild -NoPrompt -Filter 'FullyQualifiedName~AgentCard|FullyQualifiedName~AgentPromptDropTests|FullyQualifiedName~AgentEnvironmentTests|FullyQualifiedName~SubagentPlacementTests|FullyQualifiedName~AgentTerminalOverlayTests|FullyQualifiedName~MissionControlWindowTests|FullyQualifiedName~AnnotationPersistenceTests|FullyQualifiedName~CanvasAnnotationTests|FullyQualifiedName~AnnotationClipboardTests'
  powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -NoBuild -NoPrompt
  ```

#### 1.5 Implementierungsfreigabe und native Baseline-Ausnahme

Der Architect akzeptiert für Phase 1 die fünf vorbestehenden nativen Testfehler aus der vom Programmer als `dc7ef9` gemeldeten Baseline-Reproduktion. Der gezielte Baseline-Lauf im separaten Checkout `phase1-native-baseline-fe8ddf0d` und beide nativen Phasen der Implementierungsläufe stimmen für jeden Fall beim Testnamen, bei der Fehlermeldung und beim ersten Testquellcode-Frame überein. Der Baseline-TRX enthält keinen Commit-SHA, und `dc7ef9` ist lokal nicht auflösbar. Der verifizierte direkte Parent des Implementierungscommits ist `bdc7ef9bd45e213c19793cba6a7aa9458cb7bf33`. Dieser Commit enthält gegenüber seinem Parent ausschließlich Änderungen an den beiden Architektur-Dokumenten.

| Akzeptierter nativer Testfall | Fehlersignatur |
| --- | --- |
| `WebResourcePlacementNativeTests.SmallWorkAreaCanZoomOutAndPanWithoutCancellingPlacement` mit `keyboard: false` | `InvalidOperationException` durch leeren Nullable-Wert, `WebResourcePlacementNativeTests.cs` Zeile 143. |
| `WebResourcePlacementNativeTests.SmallWorkAreaCanZoomOutAndPanWithoutCancellingPlacement` mit `keyboard: true` | `InvalidOperationException` durch leeren Nullable-Wert, `WebResourcePlacementNativeTests.cs` Zeile 143. |
| `OverviewToolIntegrationTests.WindowDoubleClickStillNavigatesAfterTheSecondMouseDownAcquiresOwnership` | Erwartet `Hidden`, erhalten `Zooming`, `OverviewToolIntegrationTests.cs` Zeile 30. |
| `ShapeEditorTests.ShapeEditorUIAllowsStylingDepthAndDimensions` | `InvalidOperationException`, da die Sequenz kein passendes Element enthält, `ShapeEditorTests.cs` Zeile 127. |
| `OverviewWindowInteractionIntegrationTests.InteractControlWheelPansCanvasWithoutActivatingApp` | Erwarteter Zoom `1`, erhalten etwa `0,9`, `OverviewWindowInteractionIntegrationTests.cs` Zeile 288. |

Der vollständige Release-Lauf unter Mutex bleibt Pflicht. Die fokussierte Suite und die nicht-native Phase müssen vollständig bestehen. In der nativen Phase sind ausschließlich die oben aufgeführten Fehler mit übereinstimmender Signatur zulässig. Jeder weitere oder abweichende Fehler blockiert die Abnahme. Die zuletzt dokumentierten Läufe ergaben 136 bestandene fokussierte Tests, 2.042 bestandene nicht-native Tests sowie 299 bestandene und fünf fehlgeschlagene native Tests. Der Runner meldet die fünf Ausnahmen weiterhin als Fehler. [Code-Review und Testartefakte](../../../agent_card_phase1/.agents/specs/REVIEW_REPORT_phase_1.md#test-evidence-and-native-baseline) · [Architect-Freigabe](ARCHITECT_REVIEW_phase_1.md#implementation-review-disposition)

`AgentCardController.cs`, `AgentCardLayout.cs`, `AgentCardChromeRenderer.cs` und `AgentSatellitePillRenderer.cs` bleiben direkt unter `Source/Overlays/Overview/`. Die Ablage bei `MissionCardLayer.cs` und den bestehenden Agent-Card-Komponenten ist freigegeben, da die geplante Trennung der Verantwortlichkeiten bereits in den vier Typen umgesetzt ist.

---

### Phase 2: Eck-Zahnrad, Plug-Sockets, Hover-Tooltips & Uhrzeigersinn-Animation

#### 2.1 Umfang & Zustandsvertrag

Basis ist der Phase-1-Merge `357a8b10fd8a138e6f4e07614a1d0ecd8cd082ab` auf `agent_card_plugs_refactoring` im Fork `schnepg1/CanvasWindowComposer`. `AgentCardLayout` liefert die DIP-Rechtecke für Card-Chrome und Klicks. `MissionCardLayer` zeichnet in Dokumentreihenfolge, projiziert je Karte einmal und verwendet derzeit den Card-Body zum Viewport-Culling. `AgentCardController.HitCard` ist der bestehende Body-Hit für Auswahl und Navigation und bleibt dafür zuständig. [Layout](../../Source/Overlays/Overview/AgentCardLayout.cs) · [Layer](../../Source/Overlays/Overview/MissionCardLayer.cs) · [Controller](../../Source/Overlays/Overview/AgentCardController.cs)

- `CanvasAnnotation.AgentPlugs?.Expanded == true` ist das persistierte Ziel. Fehlender Zustand bedeutet geschlossen. `AgentCardController.SetPlugsExpanded(Guid cardId, bool expanded)` prüft aktuelle Karte, Desktop, Sichtbarkeit im Karten-Query und World-Höhe. Bei einer Änderung aktualisiert der Controller genau einmal über `AnnotationDocument.Update`, erstellt beim ersten Öffnen den optionalen Zustand und erhält vorhandene Slots samt `Deployed`, IDs und Offsets. No-Op, unbekannte Karte, Inventar und kompakte Karte erzeugen keinen Eintrag. Der bestehende `Changed`-Pfad speichert und publiziert die Szene. Animation und Hover bleiben UI-Zustand. Phase 3 übernimmt Socket-Drag, Kabel und Satelliten.
- `WorldHeight <= 60` erzwingt geschlossen. Legt eine Größenänderung die Karte als Pill ab, schreibt dieselbe Annotationstransaktion `Expanded = false` und die neuen Bounds. `CollapseAgentCard` schließt und unregistriert das Terminal weiterhin vor der Größenänderung. `CanvasAnnotation.NormalizeCompactAgentPlugs()` und `AgentCardLayout.IsCompact` verwenden dieselbe Konstante `AgentCardPlugsState.CompactCardWorldHeight`. Die Normalisierung schließt vorhandenen Plug-Zustand bei kompakten Karten beim Laden und auf den Schreibpfaden `Put`, `Update`, `ApplyBatch` und `ApplyDerivedChange` vor dem Speicher- und History-Vergleich. Die bestehende Validierung prüft die übrigen Felder unverändert. Null bleibt null. Undo/Redo stellen bereits normalisierte Snapshots wieder her. Undo einer Größenänderung darf die vorherige geöffnete Vollkarte wiederherstellen. Normales Wiedervergrößern einer Pill lässt die Plugs geschlossen.
- Geladene oder neu sichtbare Vollkarten mit `Expanded = true` erscheinen vollständig geöffnet. Mini-LOD durch Zoom unterhalb 160×50 DIPs blendet die Plug-Leiste temporär aus und behält das gespeicherte Ziel bei. Der Wechsel zur Pill beendet die Animation sofort, verwirft Hover und zeichnet ausschließlich die kompakte Karte.

#### 2.2 Geometrie, Zeichenfolge & Input

Alle UI-Rechtecke sind monitorlokale DIPs. Es gelten das vorhandene Sichtbarkeitsminimum von 6×4 DIPs für die Karte und `HasCardControls` (mindestens 160×50 DIPs) für die Plug-Leiste auf Vollkarten. `AgentCardLayout.PlugGearRect` liefert für die Vollkarte `(L−6, T−16, 24, 24)` mit `L = card.Left`, `T = card.Top`. Die Unterkante liegt bei `T+8` und lässt 2 DIPs Abstand zum Avatar bei `T+10`. `AgentCardLayout` liefert auch Anker, Normalen und sichtbare Socket-Kreise an Renderer und Picking. Der neue `AgentPlugRenderer` zeichnet je Karte nach dem Pop des Body-Clips. Der Surface-Viewport-Clip bleibt aktiv.

Die Plakette nutzt einen um 6 DIPs gerundeten dunklen Hintergrund und einen innen liegenden 1-DIP-Rand. Das mittige Gear-Glyph passt in 14×14 DIPs. Nur das Glyph erhält einen WPF-`RotateTransform` um den Mittelpunkt der Plakette mit dem Winkel `90° × gearProgress` im Uhrzeigersinn. Hintergrund und Hit-Rechteck bleiben fest. Der Renderer lädt die Glyph-Geometrie und die festen Brushes/Pens einmal und friert sie ein. Jede Operation mit `PushTransform` oder `PushClip` erhält das zugehörige `Pop`.

| Uhrposition | Plug und Tooltip | Kantenanker | Auswärtsnormale | Farbe |
| --- | --- | --- | --- | --- |
| 12 | `Role` · Role | `((L+R)/2, T)` | `(0, −1)` | Amber `#F59E0B` |
| 3 | `Context` · Context | `(R, (T+B)/2)` | `(1, 0)` | Emerald `#10B981` |
| 6 | `KnowledgeBrain` · Knowledge Brain | `((L+R)/2, B)` | `(0, 1)` | Purple `#8B5CF6` |
| 9 | `Rules` · Rules & Prohibitions | `(L, (T+B)/2)` | `(−1, 0)` | Red `#EF4444` |

`R = card.Right`, `B = card.Bottom`. Der Socket-Mittelpunkt ist `anchor + normal × (10 DIP × p)`. Zeichne bei `p > 0` einen Kreis mit Radius 7 DIPs, dunkler Füllung, 1,5-DIP-Farbring und mittigem Farbpunkt mit Radius 2 DIPs. Der Ring liegt innerhalb des nominalen Radius. Opazität ist `Clamp(p, 0, 1)`. Der maximal 7 DIPs in den Card-Body ragende Teil bleibt frei von Phase-1-Steuerelementen. Bei `p = 0` fehlt der Socket. Die vier Reihenfolgepositionen hängen an `AgentPlugKind` und gelten auch ohne gespeicherte Slots.

- **Culling und Ebenenfolge.** Pro Karte `WorldToDip` einmal anwenden. Für das Culling die Vereinigung aus Body, sichtbarer Plakette und aktuell gezeichneten Socket-Bounds verwenden. Falls nur Außen-Chrome in den Viewport ragt, bleibt es sichtbar. Zeichnen in Dokumentreihenfolge als Body → Sockets → Plakette pro Karte, danach Tooltip oberhalb der Karten derselben Annotation-Surface. So überdeckt eine spätere Karte frühere Karten mit ihrem Body und Außen-Chrome.
- **Picking.** Controller und Painter verwenden dieselbe Geometrie. `AgentCardController.HitPlugChrome(CanvasPointer pointer, long now, Func<MissionAgentCard, long, AgentPlugAnimationSample> sample)` liefert den sichtbaren Gear- oder Socket-Treffer mit Karten-ID und Art. Der Controller rechnet `pointer.View.LocalToDip(pointer.Position)` einmal um, beschränkt den Treffer auf den Viewport dieses Passes und prüft Karten in umgekehrter Zeichenreihenfolge. Pro Karte gilt Plakette → Socket-Kreis → Body als Blocker für die Außen-Chrome tieferer Karten. Die Plakette verwendet ihr festes Rechteck. Sockets verwenden den sichtbaren Kreis bei `p > 0`. Dieser Pfad umgeht `HitMissionCard` und dessen World-Body-Containment allein für Außen-Chrome. Tooltip-Flächen nehmen an keinem Hit-Test teil.
- **Routing.** In `OverviewManager.Missions.TryInspectMission` bleibt der bestehende Tool-/Modifier-Guard vorne. Nach den frühen Prüfungen in `HandleMouseDown` (Live-Window-Input, Menü-/Editor-/Platzierungsmodus und Navigation per Space/Middle) erhält ein sichtbarer Gear-Hit Vorrang vor Missionsheader und Body. Der Klick ist ausschließlich für unmodifiziertes Links in Select/Navigate bei freiem Canvas verfügbar und nutzt dieselbe Host-Sperrprüfung wie der Hover. Er konsumiert den Down und aktualisiert genau einmal. Der Host reicht `MouseEventArgs.Clicks` über einen optionalen Parameter von `TryInspectMission` weiter. Beim zweiten Down eines Doppelklicks auf die Plakette (`Clicks > 1`) konsumiert der Host den Treffer ohne zweiten Toggle. `HandleDoubleClick` beendet einen Gear-Hit vor Body-Navigation, Fensternavigation und Textplatzierung. Socket-Treffer bleiben für Klicks und Drags passiv. Missionsheader, Body-Steuerelemente und Prompt-Drop behalten ihren bisherigen Pfad für alle anderen Treffer.

#### 2.3 Animation & Lebenszyklus

`Modules/CanvasView/AgentCards/AgentPlugAnimationState.cs` hält pro animierter Karte reine Zeitsegmente. Der Vertrag umfasst `Retarget(bool expanded, long now, bool animate)`, `AgentPlugAnimationSample Sample(long now)` (Gear-Fortschritt, vier Socket-Fortschritte und Aktivität) und `IsAnimating(long now)`. Der Host verwendet eine gemeinsame monotone Millisekunden-Uhr für Retargeting, Picking und `HasAnimatedContent`. Zeichnen nutzt `OverviewAnnotationContext.Timestamp` aus derselben Zeitbasis. Tests geben die Zeit explizit vor. Fortschritt wird aus Zeitsegmenten abgeleitet und lässt sich auf mehreren Monitoren ohne Seiteneffekte abtasten.

- **Reihenfolge und Dauer.** Beim Öffnen laufen Role → Context → Knowledge Brain → Rules mit Verzögerungen 0, 65, 130 und 195 ms. Beim Schließen laufen Rules → Knowledge Brain → Context → Role mit denselben Verzögerungen. Jedes Socket-Segment dauert 180 ms. Ein normaler vollständiger Durchlauf endet nach 375 ms. Gear startet ohne Verzögerung und dauert 180 ms.
- **Interpolation.** Für jedes Segment gilt `u = Clamp((now − start − delay) / 180.0, 0, 1)`, `p = from + (to − from) × ease(u)`. Gear und Schließen nutzen `ease(u) = u²(3 − 2u)`. Öffnende Socket-Segmente mit `from < 1` nutzen Ease-Out-Back mit `v = u − 1` und `ease(u) = 1 + 2.70158v³ + 1.70158v²`. Socket-Fortschritt bleibt im Intervall 0 bis 1,12. Am Ende wird exakt das Ziel 0 oder 1 zurückgegeben. Damit geht der Overshoot nur nach außen. Gear bleibt im Intervall 0 bis 1.
- **Richtungswechsel.** Beim Umschalten zuerst alle aktuellen Werte abtasten und die neuen Segmente an genau diesen Werten starten. Bereits am neuen Ziel stehende Tracks entfallen. Die verbleibenden Socket-Tracks belegen lückenlos die Stagger-Positionen in der Reihenfolge des neuen Ziels. Verzögerte Segmente halten ihren Startwert. Beispiel: Schließen nach teilweise geöffnetem Role-Socket startet dessen Rücklauf sofort, wenn die anderen drei noch geschlossen sind.
- **Dokument und Timer.** Der Host gleicht Ziele zu Beginn von `OnAnnotationsChanged` vor der Szenenpublikation ab. So sieht auch der synchron ausgelöste erste Frame den Übergang. Änderungen eines sichtbaren Vollkarten-Ziels aus Undo/Redo nutzen denselben Pfad. Neu angezeigte Karten werden im Zielzustand initialisiert. Pro aktiver Karte bleibt höchstens ein Übergangssatz, der bei Zielerreichung, Entfernung, Einlagerung oder Wechsel zur Pill freigegeben wird. Desktopwechsel, Overview-Ausblendung und Dispose verwerfen Übergänge und Hover.
- **Reduzierte Bewegung und Ruhe.** Die bestehenden `ReduceMotion`- und `MotionActive`-Signale in `OverviewManager.Zones.RefreshToolPreview` übernehmen den Endzustand sofort und beenden vorhandene Plug-Animationen. `MissionCardLayer.HasAnimatedContent` liefert nur während laufender Plug-Übergänge true. Eine Zustandsänderung publiziert einen Frame, damit `OverviewAnnotationSurface.Update` den vorhandenen Render-DispatcherTimer (`_glowTimer`, 16 ms) einschaltet. Der letzte Tick invalidiert den Endframe. Im Ruhezustand erzeugt Phase 2 weder Timer-Ticks noch periodische Invalidierungen. Andere bestehende animierte Layer behalten ihren eigenen Bedarf.

#### 2.4 Hover-Tooltips im Canvas

Der Host ermittelt über `HandleMouseMove` den Hover mit demselben Chrome-Hit-Test wie beim Klick. Beide verwenden einen Host-Guard für ruhendes Zooming in Select/Navigate. Er schließt laufende Tools, `CameraActivityInProgress`, `CanvasInputSuspended`, Live-Window-Input und `HasBlockingModalOrDropdownUi` aus und respektiert die vorhandenen Guards für Intro, Space-Navigation und Zone-/Background-Gesten. Ergänze das Annotation-Kontextmenü in der zentralen Menü-/Modalprüfung. Ein Gear- oder Socket-Hit unterdrückt den Start eines neuen Fenster-Peeks an dieser Position. Der Host merkt den Pass und das Ziel (Karten-ID plus Gear oder Plug-Kind). Er publiziert nur Zieländerungen. Hover während einer Socket-Bewegung wird erst beim nächsten zulässigen MouseMove nach dem Einrasten angezeigt. Das Gear zeigt „Show plugs“ oder „Hide plugs“ entsprechend dem Ziel.

Der Tooltip wird aus einer passbezogenen Snapshot-Eigenschaft auf `OverviewAnnotationSnapshot` als WPF-`DrawingContext`-Zeichnung erzeugt. `RefreshToolPreview` übernimmt das Hover-Ziel nur in den besitzenden Monitor-Pass. Der Painter prüft, ob das Ziel in diesem Frame weiterhin sichtbar ist, und verankert Text und Hintergrund am sichtbaren Chrome-Rechteck. Der Tooltip sitzt mit 8 DIPs Abstand über dem Ziel, bei Platzmangel darunter, und wird mit 8 DIPs Abstand zum Viewport-Rand horizontal und vertikal begrenzt. Text wird auf höchstens 220 DIPs Gesamtbreite mit 8 DIPs Innenabstand umgebrochen. Bei zu kleinem Viewport entfällt der Tooltip. WPF zeichnet auf der bestehenden passiven Annotation-Surface. Phase 2 benötigt dafür weder ein Popup noch ein neues HWND. MouseLeave, Capture- oder Fokusverlust, Pan/Zoom, Monitor-DPI-Wechsel, modale Übernahme, Zieländerung, Kartenentfernung und Lifecycle-Wechsel löschen den Hover. Ein verspätetes MouseLeave eines anderen Passes löscht keinen aktuellen Hover.

#### 2.5 Verifikation

Die Managed-Tests verwenden eine explizite Uhr und STA-`DrawingVisual`-Tests ohne aktiven Desktop-Fokus. Der native Integrationstest gehört zur Kategorie `NativeRendering`. Er greift über die normalen Overview-Input-Einstiegspunkte auf die vorhandene WinForms-Pass- und WPF-Annotation-Surface zu. Prüfe den Außen-Hit, einen konsumierten Gear-Doppelklick, das Umlenken auf bestehende Controls bei passiven Sockets und das Ausblenden des Tooltips beim Verlassen des Passes. Testläufe erfolgen im isolierten Programmer-Worktree über den bestehenden `Global\CanvasWindowComposer.Tests`-Mutex. Die Phase-2-Abnahme verlangt einen sauberen fokussierten und vollständigen Release-Lauf.

```powershell
dotnet restore CanvasDesktop.slnx --locked-mode
dotnet build CanvasDesktop.slnx -c Release --no-restore
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -NoBuild -NoPrompt -Filter 'FullyQualifiedName~AgentPlug|FullyQualifiedName~AgentCard|FullyQualifiedName~AgentPromptDropTests|FullyQualifiedName~SubagentPlacementTests|FullyQualifiedName~AgentTerminalOverlayTests|FullyQualifiedName~OverviewAnnotationLayerTests|FullyQualifiedName~CanvasLayerCoordinatorTests|FullyQualifiedName~CanvasPeekIntegrationTests|FullyQualifiedName~CanvasPeekPolicyTests|FullyQualifiedName~UnifiedDockTests|FullyQualifiedName~UnifiedCanvasControlTests'
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -NoBuild -NoPrompt
```

---

### 4.3 Phase 3: Astroneer-Stromkabel & Drag-to-Spawn der 4 Plug-Elemente

**Basis** ist Merge `dc54e52dc838fe531b734e9766626a8b1676c559` auf `agent_card_plugs_refactoring`. Phase 2 liefert die farbigen Socket-Anker und das gestaffelte Sampling, sowie die Trefferreihenfolge über `AgentCardController.HitPlugChrome`. `MissionCardLayer` zeichnet bislang Body, Sockets, Gear und Tooltips. Der Host taktet produktive Annotation-Surfaces gemeinsam über `TickAnnotationAnimation`. Die vorhandene Pointer-Capture übernimmt Surface und Button bis zum passenden Release. [Socket-Layout](../../Source/Overlays/Overview/AgentCardLayout.cs#L9) · [Plug-Renderer](../../Source/Overlays/Overview/AgentPlugRenderer.cs#L10) · [Plug-Lebenszyklus](../../Source/Overlays/Overview/OverviewManager.AgentPlugs.cs#L27) · [Karten-Layer](../../Source/Overlays/Overview/MissionCardLayer.cs#L24) · [Gemeinsamer Takt](../../Source/Overlays/Overview/OverviewManager.Frames.cs#L17) · [Capture-Controller](../../Modules/CanvasView/CanvasToolController.cs#L26)

#### 3.1 Deployment und Drag-Transaktion

- **Identität und Speicherung.** Jede Verbindung und jeder Satellit verwendet denselben Schlüssel `(CardId, AgentPlugKind)`. Die bestehende eindeutige Slot-Liste und Version-1-JSON bleiben der einzige persistierte Zustand. Ein Drop ins Canvas erzeugt oder aktualisiert den Slot mit `Deployed = true` und `RelativeOffset = dropWorld − (card.Bounds.X, card.Bounds.Y)`. Der Port des Satelliten sitzt exakt am Drop. Ein zweiter Drag am gleichen Socket versetzt dieselbe Verbindung. Drop auf den Body der Quellkarte oder zurück auf den eigenen Socket setzt nur `Deployed = false`. Vorhandene Slot-Felder einschließlich des letzten Offsets bleiben erhalten. Eine Rückgabe ohne Deployment ist ein No-Op. Ein Gear-/Pill-Wechsel ändert lediglich die Sichtbarkeit und `Expanded`. Beim bewussten Wiederöffnen erscheinen die gespeicherten Deployments an ihren letzten Offsets.
- **Commit-Grenze.** `AgentCardController.TrySetPlugDeployment(AgentPlugDragSource source, CanvasPoint? dropWorld)` verwendet `null` für die Rückgabe. Der beim Press erfasste Wert `AgentPlugDragSource` enthält Desktop, Karten-ID, Kind, ursprüngliche Karten-Bounds und den ursprünglichen Slotwert. Vor dem Commit erneut die Karte aus dem aktiven Desktop-Query, offenen Vollkartenzustand, Bounds und erwarteten Slotwert prüfen. Unabhängige Dokumentänderungen lassen den Drop zu. Quelle entfernt, verschoben, eingelagert, geschlossen oder konkurrierend geändert führt zum Abbruch. Prüfe Drop und resultierenden Anker auf endliche World-Koordinaten innerhalb des bestehenden Canvas-Bereichs von ±10.000.000 je Achse. Nur ein gültiger, verändernder Drop ruft `AnnotationDocument.Update` genau einmal auf. `Changed` übernimmt Speichern und Visuallayout. Undo/Redo stellen das Slot-Deployment gemeinsam mit dem Offset wieder her. Alte, gültige Version-1-Dateien dürfen größere finite Offsets enthalten. Laufzeitlayout und Physik überspringen nicht darstellbare Anker und erhalten die gespeicherten Daten.
- **Press und Capture.** Neuer datenbasierter `AgentPlugCanvasTool : ICanvasTool` in `Modules/CanvasView/AgentCards/` mit Host-Callbacks für Source-Probe, Drop-Klassifizierung und Commit. Er zeigt einen lesbaren Preview-Wert für Quelle und Cursor. `HandleMouseDown` versucht das Tool nach den bestehenden Live-Input-, Modal-, Menü-, Editor-, Space- und Middle-Pan-Guards, vor `TryInspectMission` und dem normalen Tool-Router. Erforderlich sind unmodifiziertes Links in Select/Navigate, freier Canvas, ein topmost Treffer aus `HitPlugChrome` auf einem sichtbar geöffneten und eingerasteten Socket und eine freie Pointer-Ownership. Gear bleibt im bestehenden Pfad. Eine Press-Sequenz auf einem Socket wird erfasst und aktiviert die Vorschau ab 4 monitorlokalen DIPs Distanz zum Down. Ein Klick unterhalb der Schwelle bleibt ohne Edit. Der zweite Down und das DoubleClick-Ereignis auf dem Socket werden konsumiert, damit keine Karten- oder Fensternavigation ausgelöst wird.
- **Ein Pointer-Owner.** Erweitere `CanvasToolController.TryBeginTool(CanvasPointer, ICanvasTool candidate)` um eine stattdessen für diese Geste verwendete Tool-Instanz. Der konfigurierte Router bleibt eingestellt. `OwnsTool(ICanvasTool)`, Move, Release, Cursor und Cancel verwenden den aktiven Owner. Beim Release übernimmt der Controller die vorhandene Prüfung von Start-Surface und Button und setzt die Ownership vor dem Callback zurück. Das Tool verwirft seine Armed-/Preview-Daten ebenfalls vor dem möglichen Commit. `HandleMouseMove` und `HandleMouseUp` führen den aktiven Plug-Drag vor Fenster-/Inventar-/Tool-Fallbacks aus. `ApplyPointerCapture` bleibt Eigentümer der WinForms-Capture. Sekundäre Buttons, Wheel und weitere Downs können einen laufenden Plug-Drag weder übernehmen noch committen.
- **Drop-Klassifizierung.** Die Capture bleibt am Start-Pass. Rechne die lokalen physischen Pixel des besitzenden Passes in virtuelle Pixel um. Bestimme aus den halb offenen Monitor-Bounds den sichtbaren Ziel-Pass. Für Treffer dessen lokale Pixel/DIPs verwenden, für die Speicherung einmal in World-Koordinaten umrechnen. So funktioniert auch ein Release auf einem anderen sichtbaren Monitor, den das Startfenster durch Capture empfängt. Maßgeblich ist der oberste Treffer in der bestehenden Gear-/Socket-/Body-Zeichenreihenfolge. Eigener Body oder eigener Socket ist Rückgabe. Andere Card-Bodies, Gear, andere Sockets, modale Ziele und Punkte außerhalb des sichtbaren Canvas sind ungültig. Die übrige Canvas-Fläche ist ein gültiger Spawn-Punkt. Escape, Capture-/Fokusverlust, Modus- oder Desktopwechsel, verdeckender Editor, invalidierte Quelle und Dispose löschen Preview und Capture ohne Mutation. Der bestehende Textkarten-Prompt-Drop bleibt beim Selection-Tool.

#### 3.2 Catenary-Näherung und Feder

Neues `Modules/CanvasView/AgentCards/AgentCablePhysics.cs`. Das reine Modell erhält World-Endpunkte und monotone Zeit, gibt einen kubischen Bézier-Abschnitt mit festen Endpunkten aus und berichtet, ob es weiter schwingt. Vertrag pro Kabel `Reset(CanvasPoint socket, CanvasPoint target, long now)`, `Advance(CanvasPoint socket, CanvasPoint target, long now)`, `CurrentCurve` und `IsSettled`. Viewport, Zeichnung und Modellpersistenz bleiben außerhalb des Solvers.

- **Ruheform und Spannung.** Für `S` und `E`, `d = |E − S|`, `mid = (S+E)/2`. Setze `q = Clamp((d − 160)/480, 0, 1)` und `tension = q²(3 − 2q)`. Der statische Durchhang ist `sag = min(96, 0.30d) × (1 − 0.90tension) × abs(E.X − S.X)/d` in World-Units bei `d > 1`, sonst 0. World-Y wächst nach unten. Das Federziel ist `mid + (0, sag)`. Damit hängt eine kurze bis mittlere Verbindung sichtbar durch, eine lange Verbindung wird straffer, und eine senkrechte Verbindung vermeidet eine Schlaufe.
- **Bewegung.** Integrationszustand sind Mittelpunkt `M` und Geschwindigkeit `V`. Semi-implizit pro Schritt `V += (64 × (goal − M) − 12 × V) × dt`, danach `M += V × dt`, mit `dt = 1/120 s`. Maximal acht Schritte pro Host-Tick, darüber liegende Zeit verwerfen. Gleiche Zeitstempel integrieren nur einmal und dürfen die Endpunkte aktualisieren. Begrenze `|M − goal|` auf `min(56, 0.25d)` und `|V|` auf 480 World-Units/s. Nach vier aufeinanderfolgenden ruhigen Schritten unter 0,25 World-Units Positionsfehler und 1 World-Unit/s Geschwindigkeit auf das exakte Ziel setzen und den Solver ruhen lassen. Neue Endpunkte wecken ihn wieder. Teleport beim Desktop-/Szenenwechsel initialisiert die Ruheform. Kamerapan und Zoom ändern nur die Projektion, ein Drag der Karte oder des Cursor-Endpunkts versetzt die World-Endpunkte und löst Nachschwingen aus. Zusammenfallende Endpunkte setzen die Feder zurück und ergeben eine degenerierte Kurve ohne sichtbaren Strich.
- **Kurve und Trimming.** Mit `D = M − mid` sind die Kontrollpunkte `C1 = S + (E−S)/3 + (4/3)D` und `C2 = S + 2(E−S)/3 + (4/3)D`. Dadurch liegt `B(0.5) = M`. 32 Segmente genügen für die Kurvenabtastung. Für Trim und Pulspositionen die kumulierte Bogenlänge in World-Units verwenden und zwischen Samples interpolieren. So teilen alle Pässe sichtbares Kabelende und Node-Anker. Kurze/degenerierte Pfade mit Länge null überspringen. Die World-Quelle ist der Kantenmittelpunkt der Karte. Beim Zeichnen führt eine lokale Korrektur den ersten Punkt an den sichtbaren `AgentCardLayout.SocketCenter`. Sie fällt quadratisch über die ersten `min(24 DIPs, sichtbare Pfadlänge)` auf null und erhält das sichtbare Ende. Der Host simuliert denselben World-Pfad einmal für alle Pässe. Der Monitor-Clip bleibt aktiv.

#### 3.3 Darstellung, Follow und Einfahren

- **Kabel-Painter.** Neuer `AgentCableRenderer` in `Source/Overlays/Overview/` zeichnet den beschnittenen Pfad in DIPs mit runden Enden. Auf den 10-DIP-Schlagschatten mit 2 DIPs Y-Offset folgen 7-DIP-Gummimantel (`#161821`), 5-DIP-Glow mit niedriger Deckkraft und der 2,5-DIP-Farbkern. Die Farbe kommt für alle Pässe aus `AgentCardLayout.PlugSockets`. Die Mitte jedes 14-DIP-Glanzsegments läuft mit 160 World-Units/s entlang der Bogenlänge vom Socket zum Ende. Die Mitten haben 64 World-Units Abstand und verwenden dieselbe Phase in allen Viewports. Die Segmente bleiben auf den sichtbaren Pfad begrenzt. Pulse laufen beim Ziehen, Ein-/Ausfahren und auf deployed Kabeln für eine 600-ms-Nachlaufzeit nach Deployment oder der letzten Endpunktbewegung. Eine bewegungslose Drag-Vorschau bleibt nach Ablauf statisch. Der Kern leuchtet auch in Ruhe. Pens/Brushes und Vektor-Icons sind eingefrorene WPF-Ressourcen.
- **Satelliten-Painter.** Neuer `AgentPlugNodeRenderer` zeichnet je sichtbarem Deployment genau eine 228×84-DIP-Plakette, Radius 8, mit farbigem Port am oberen linken Anker. Der Port markiert den Drop und dient als exaktes Kabelende. Icon, Titel und Platzhalter liegen innerhalb des Rahmens. Die Kacheln sind passive Platzhalter. Textkarten-Andocken folgt in Phase 4, die Lupe erhält ihren Modus in Phase 5 und das Knowledge-Brain-Feld bleibt deaktiviert.

  | Socket | Farbe | Plakette |
  | --- | --- | --- |
  | 9 Uhr · Rules | Rot `#EF4444` | Verbotsschild-Icon und leere gestrichelte Textkarten-Kachel |
  | 12 Uhr · Role | Amber `#F59E0B` | Feder-und-Schriftrollen-Icon und leere gestrichelte Textkarten-Kachel |
  | 6 Uhr · Knowledge Brain | Violett `#8B5CF6` | Brain-Icon und deaktivierter Dropdown „Knowledge Brain — Modul folgt“ |
  | 3 Uhr · Context | Emerald `#10B981` | Pinboard-Icon, leere gestrichelte Textkarten-Kachel und Lupe |

- **Follow und Zeichenfolge.** Der Node-Port liegt bei `visualCardBounds.Origin + RelativeOffset`. `RefreshToolPreview` leitet die visuellen Card-Bounds für freie Auswahlbewegungen aus `CanvasSelectionTool.Ghosts` und `Offset` ab. Für einen Mission-Frame-Move dieselbe `CanvasSelection.Expand`-Mitgliedschaft wie `OnZoneToolCompleted` und die Zone-Gestendeltas verwenden. Das gemeinsame Frame-Snapshot liefert die Bounds an Body, Sockets, Kabel, Node und Auswahlrahmen. Die bisherige Ghost-Fläche des bereits mitwandernden Cards entfällt. Beim Commit oder Cancel werden dokumentierte Bounds erneut zur Quelle. Damit folgen Body und Node live in World-Koordinaten, während die Feder ihre Form nachführt. Überschreibe beim Drag eines bereits deployed Slots nur dessen präsentierte Pose mit dem Cursor-Kabel und unterdrücke den alten Node bis Commit oder Cancel. Im `MissionCardLayer` zuerst Kabel, dann Nodes, danach Karten-Body und Plug-Chrome in der bisherigen Dokumentreihenfolge zeichnen. Tooltip bleibt zuletzt. Culling berücksichtigt Kurven-Kontrollhülle samt Strichbreite und Schlagschatten sowie Node- und Card-Chrome-Bounds. Das Kabel oder der Node kann sichtbar sein, wenn die Karte außerhalb liegt. Die Phase-2-LOD-Schwelle für Plug-Chrome gilt auch für stationäre Kabel/Nodes, ohne `Deployed` zu ändern.
- **Gear, Pill und Rückgabe.** Gear-Öffnen/-Schließen trimmt pro Kind mit `Clamp(Phase2SocketProgress, 0, 1)` und dessen jeweiligem Stagger. Der Node-Port bleibt am sichtbaren Pfadende und die Node-Deckkraft folgt dem Trim. Eine Gegenrichtung verwendet den aktuellen Sample-Stand. Beim Wechsel zur Pill werden Socket und Gear wie in Phase 2 sofort ausgeblendet. Der Host hält vor dem Löschen der Full-Card-Pose die zuletzt sichtbaren Kabel/Nodes fest und trimmt diese über 240 ms mit `1 − smoothstep(u)` ein. Das Quellende wandert in derselben Zeit zur Pill-Mitte, der Node bleibt am sichtbaren Ende. Bei Undo oder erneuter Öffnung währenddessen übernimmt der neue Zustand den Schlüssel und entfernt den alten Auslauf. Ein Drop auf den eigenen Body/Socket setzt den Slot zurück und zieht nur die verbleibende Cursor-Vorschau in 120 ms ein. Keine zweite alte Node-Pose erscheint. Kartendelete, Inventar, schließen des Overview und Desktopwechsel entfernen alle zugehörigen Laufzeitdaten.
- **Renderbedarf.** `OverviewManager.AgentPlugs.cs` hält aktive Cable-Solver und befristete Rückzüge auf dem UI-Thread. `RefreshToolPreview` publiziert aktuelle Eingabe-/Dokumentgeometrie vor dem ersten Render. `OverviewManager.Frames.TickAnnotationAnimation` schreitet mit demselben monotonen Zeitstempel für alle sichtbaren Pässe fort. Jeder Solver wird je Zeitstempel höchstens einmal integriert. Layer und Renderer lesen nur die gemeinsame Cable-Pose. Erweitere die Sichtbarkeitsprüfung in `SyncAgentPlugTargets` um die konservative Kabelhülle und Node-Bounds aus §3.3, damit sichtbare Außenverbindungen auch ohne sichtbaren Card-Body ausfahren oder einziehen. `MissionCardLayer.HasAnimatedContent` ergänzt Bedarf für sichtbare, noch schwingende Solver, zeitlich begrenzte Pulse und Ein-/Ausfahrtrims. Ein ruhender Solver bleibt auch während eines reinen Lichtpulses ohne Physikschritte. Der letzte Tick publiziert die Endpose. Verliert eine Verbindung alle sichtbaren Pässe, darf die Laufzeitpose verworfen und bei Wiederkehr in Ruhe neu aufgebaut werden. Geschlossene, verdeckte oder stehende Verbindungen erzeugen danach keine weiteren Plug-Ticks, keine Physikschritte und keine periodischen Invalidierungen. Reduzierte Bewegung und bestehende Camera-Motion-Sperren setzen die Ruheform und den Zielzustand sofort, schalten Pulse ab und lassen eventbasierte Pointer-Frames weiterhin statisch aktualisieren. Der bestehende Bedarf anderer Layer bleibt unabhängig.

#### 3.4 Verifikation

Die fokussierte Prüfung umfasst reine Physik- und Tool-Tests, STA-Zeichnung und einen `NativeRendering`-Integrationstest über die bestehende Overview-WinForms-/WPF-Ereignisroute. Der native Fall prüft Capture und Ownership, Deploy/Return mit gemischter DPI, sichtbare Anker beim Kartenmove, Gear-/Pill-Lifecycle und das Stoppen des Animationstimers. Nutze die bestehenden Phase-2-Testmuster für zusätzliche Passes und gesteuerte DPI-Wechsel. Prüfe Monitorgrenzen und negative Ursprünge mit deterministischen Monitor-Bounds, damit der Test auf einem einzelnen physischen Monitor reproduzierbar bleibt. Führe fokussierte und vollständige Release-Tests im isolierten Worktree über den benannten Mutex `Global\CanvasWindowComposer.Tests` aus. Lege TRX einschließlich der nativen Phase zur Review vor. Frühere Baseline-Ausnahmen gelten für ihre jeweilige Freigabe. [Vorhandene Pass- und DPI-Tests](../../Tests/AgentPlugOverviewIntegrationTests.cs#L311)

```powershell
dotnet restore CanvasDesktop.slnx --locked-mode
dotnet build CanvasDesktop.slnx -c Release --no-restore
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -NoBuild -NoPrompt -Filter 'FullyQualifiedName~AgentCable|FullyQualifiedName~AgentPlug|FullyQualifiedName~AgentCard|FullyQualifiedName~AgentPromptDropTests|FullyQualifiedName~CanvasToolControllerTests|FullyQualifiedName~SpatialSelectionOverviewTests|FullyQualifiedName~OverviewAnnotationLayerTests|FullyQualifiedName~ZoneOverviewIntegrationTests|FullyQualifiedName~CanvasLayerCoordinatorTests|FullyQualifiedName~CanvasPeekIntegrationTests|FullyQualifiedName~CanvasPeekPolicyTests|FullyQualifiedName~UnifiedDockTests|FullyQualifiedName~UnifiedCanvasControlTests'
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -NoBuild -NoPrompt
```

##### Phase-3-Mergefreigabe und native Baseline-Ausnahme

Der Architect akzeptiert die Implementierung aus `56bc12fa2f5ce5ac8142e936266ebae8a9815b64` auf `agent/phase3-cables-physics` und gibt den Merge nach `agent_card_plugs_refactoring` frei. Code-Review Iteration 2 bestätigt alle fünf Schritte aus §7 einschließlich der korrigierten Kabelrückgabe und der nativen Capture-Tests. Der finale Release-Lauf meldet **205 fokussierte und 2.099 nicht-native Tests ohne Fehler**, dazu **305 bestandene native Tests und fünf native Fehler**. Beide neuen nativen Kabeltests bestanden. Die Phase-3-Baseline `ffbe3f2fb7af89d68417cd060f573d5132809087` meldet 303 bestandene native Tests und dieselben fünf Fehler. [Phase-3-Testnachweise](PHASE_3_NATIVE_VERIFICATION.md#release-evidence) · [Architect-Freigabe](ARCHITECT_REVIEW_phase_3.md#implementation-and-merge-clearance)

Für Phase 3 sind ausschließlich die folgenden fünf nativen Baseline-Signaturen zulässig. Testfall einschließlich Theorieparameter, exakte Fehlermeldung und erster Testquellcode-Frame mit Zeile stimmen in den Release-TRX von Branch und Baseline überein. Die Fälle entsprechen der Ausnahmeliste aus §1.5 und der Phase-2-Code-Review. [Phase-1-Ausnahmen](#15-implementierungsfreigabe-und-native-baseline-ausnahme) · [Phase-2-Testergebnisse](REVIEW_REPORT_phase_2.md#release-test-evidence)

| Akzeptierter nativer Testfall | Fehlersignatur |
| --- | --- |
| `WebResourcePlacementNativeTests.SmallWorkAreaCanZoomOutAndPanWithoutCancellingPlacement` mit `keyboard: false` | `Nullable object must have a value.` in `WebResourcePlacementNativeTests.cs:143`. |
| `WebResourcePlacementNativeTests.SmallWorkAreaCanZoomOutAndPanWithoutCancellingPlacement` mit `keyboard: true` | `Nullable object must have a value.` in `WebResourcePlacementNativeTests.cs:143`. |
| `OverviewToolIntegrationTests.WindowDoubleClickStillNavigatesAfterTheSecondMouseDownAcquiresOwnership` | Erwartet `Hidden`, erhalten `Zooming` in `OverviewToolIntegrationTests.cs:30`. |
| `ShapeEditorTests.ShapeEditorUIAllowsStylingDepthAndDimensions` | `Sequence contains no matching element` in `ShapeEditorTests.cs:127`. |
| `OverviewWindowInteractionIntegrationTests.InteractControlWheelPansCanvasWithoutActivatingApp` | Erwartet `1`, erhalten `0,90000000000000002` in `OverviewWindowInteractionIntegrationTests.cs:288`. |

Der vollständige Release-Lauf unter `Global\CanvasWindowComposer.Tests` und fehlerfreie fokussierte und nicht-native Tests bleiben Voraussetzungen für §7. Jeder weitere oder abweichende native Fehler blockiert die Abnahme. Die fünf zusätzlichen Fälle aus Review Iteration 1 bestanden im finalen Branch-Lauf und im Baseline-Vergleich. Der Runner weist die fünf akzeptierten Fälle weiterhin als Fehler aus. [Vergleich der zusätzlichen Review-Fälle](PHASE_3_NATIVE_VERIFICATION.md#five-additional-failures-from-the-review-run)

---

### 4.4 Phase 4: Textkarten Drag-and-Drop im SIM-Karten-Tray-Verfahren

**Basis** ist Phase-3-Merge `f9f09b8aab44deffaa9360cac9aba7e6e245a4ec` auf `agent_card_plugs_refactoring`. `AgentPlugNodeRenderer` zeichnet 228×84-DIP-Plaketten am projizierten Kabelende. `MissionCardLayer` zeichnet Kabel und Nodes vor den Karten und dem Socket-Chrome. Der Selection-Drag liefert World-Offset und einen abschließenden `CanvasSelectionMove`. `MoveSelection` prüft einzelne Textkarten bisher zuerst auf Prompt-Drop. Der normale Texteditor projiziert freie Karten-Bounds und nimmt die Karte in die Auswahl auf. Phase 4 ergänzt an diesen vier Punkten Tray-Geometrie, Docking-Dispatch, gemeinsame Sichtbarkeit und einen Editor-Anker für belegte Trays. [Node-Painter](../../Source/Overlays/Overview/AgentPlugNodeRenderer.cs#L8) · [Layer-Reihenfolge](../../Source/Overlays/Overview/MissionCardLayer.cs#L39) · [Selection-Drag](../../Modules/CanvasView/CanvasSelection.cs#L97) · [Prompt-Drop](../../Source/Overlays/Overview/OverviewManager.Selection.cs#L212) · [Editor](../../Source/Overlays/Overview/OverviewManager.Annotations.cs#L431)

#### 4.4.1 Persistenz, Kardinalität und Sichtbarkeit

- **Ein einziger Slot-Link.** `AgentPlugSlotState.DockedTextCardId` verweist auf das Original. Ein freies Tray hat null, ein belegtes genau eine Karte. Jede Karte darf dokumentweit nur einem Slot gehören. Gültige Ziele sind gewöhnliche Textkarten ohne Agent-Task-ID auf demselben virtuellen Desktop, im Vordergrund und außerhalb des Inventars. Rules, Role und Context dürfen Links halten. Der Brain-Slot bleibt passiv. Gültige Links bleiben erhalten, wenn der Owner geschlossen, kompakt, im Inventar oder sein Slot vorübergehend nicht deployed ist. `AgentPlugs.Expanded` und `Deployed` regeln die Präsentation. Die Sichtbarkeit des Originals ergibt sich allein aus dem Link, ohne zusätzliches persistiertes Hidden-Flag.
- **Dokumentgrenze.** Verwende einen pro bestätigtem Dokumentzustand aufgebauten Docking-Index `DockedTextCardId → (OwnerCardId, Kind)`. `AnnotationDocument.IsDocked(Guid)` und `IsHiddenByPlugDocking(CanvasAnnotation)` liefern die gemeinsamen Abfragen. Strukturprüfung einzelner Items bleibt getrennt von der Relationsprüfung des gesamten resultierenden Dokuments. Prüfe Links vor Veröffentlichung in Konstruktor, `Put`, `Update`, `ApplyBatch` und auch `ApplyDerivedChange` ohne `addMissing`. Der Index wird vor `Changed` und bei Undo/Redo aus dem tatsächlich übernommenen Snapshot aufgebaut. Löschen eines Owners gibt seine Notizen an ihren freien Bounds frei. Löschen einer Notiz räumt ihre Slot-Referenz im gleichen Edit auf. `Delete` und `DeleteWithConnectors` behalten ihre jeweilige Pfeil-Löschsemantik. Neue ungültige Relationen werden atomar abgewiesen.
- **Version 1 und Altlasten.** Das Laden über `AnnotationPersistence` repariert ausschließlich ungültige Docking-Links vor dem Aufbau des Dokuments. Entferne leere, fehlende, typfremde, desktopfremde und unzulässige Verweise. Bei Mehrfachbindung gewinnt der erste gültige Link in Dateireihenfolge der Owner, innerhalb eines Owners in `AgentPlugKind`-Reihenfolge. Andere Slot-Daten und Notizen bleiben erhalten. Ein alter Link ohne Ziel kann damit keinen ganzen Ladevorgang oder eine Notiz blockieren. Strukturfehler und Backup-Verhalten bleiben wie bisher. Aktualisiere die Phase-1/2/3-Fixtures, die bislang eine zufällige `DockedTextCardId` nutzen, mit einer realen Textkarte desselben Desktops. Ergänze eine separate Legacy-Reparatur-Fixture.
- **Freie Canvas-Abfragen.** `CanvasAnnotationLayer` ergänzt den bestehenden Hidden-Filter. `SelectionItems` verwendet denselben Filter für Items und räumliche Projekt-Mitglieder. `AnnotationCanvasTool` wendet ihn auf `Selected`, `Select`, `Hit` und Stil-Ziele an. Clipboard, Inventar-Aufnahme, Composer-Notizen, Platzierungshindernisse und freie Aktionen mit direkter ID beachten denselben Filter. Nach `Changed` werden vorhandene Auswahlen bzw. Tool-Handles bereinigt. Verbindungs-Pfeile zu angedockten Notizen bleiben strukturell erhalten und sind bis zur Freigabe ausgeblendet. `CleanOrphanedArrows` muss angedockte IDs als existierende Anker erkennen. `ReconcileConnectedArrows` lässt ihre gespeicherten Endpunkte während des Dockings unangetastet. Beim Auswurf werden freigegebene Endpunkte mit der vorhandenen Port-Geometrie berechnet. Degenerierte Geometrie behält die letzten gültigen Endpunkte. [AnnotationDocument](../../Modules/CanvasView/Annotations.cs#L114) · [Sichtbarkeitsfilter](../../Source/Overlays/Overview/CanvasAnnotationLayer.cs#L36) · [Selection-Quellen](../../Source/Overlays/Overview/OverviewManager.Selection.cs#L72) · [Pfeilpflege](../../Source/Overlays/Overview/OverviewManager.Annotations.cs#L552)

#### 4.4.2 Tray-Treffer, Annäherung und Drop-Priorität

- **Gemeinsame Geometrie.** Gib `AgentPlugNodeLayout` an Painter und Hit-Test. Jeder Node verwendet den aktuellen `AgentCablePose`-Anker aus `AgentCableRenderer.VisibleEnd`. Das bestehende Tray-Rechteck hat relativ zur Node-Oberkante `(14, 41, 200, 30)` DIPs. `AgentCableRenderer.MeetsLod`, sichtbarer Ziel-Pass und derselbe Viewport-Clip begrenzen auch die Treffer. Interaktiv ist ein sichtbarer Node eines geöffneten Vollkarten-Owners mit deployed Slot, `ShowNode`, vollständig ausgefahrenem Trim und beendetem Gear-/Pill-Übergang. Feder- oder Lichtpulsaktivität sperrt eine ansonsten stabile Kachel nicht. Cards und Plug-Chrome überdecken Nodes. Zwischen Nodes gewinnt bei direkter Überlappung der zuletzt gezeichnete Node.
- **Preview aus Selection.** `CanvasSelectionTool` liefert die aktuelle Move-Vorschau und die finale Release-Pointer-Projektion über `CanvasSelectionMove`. Bestehende Konstruktor-Aufrufer ohne Pointer bleiben unterstützt. Verwende für Vorschau und Commit dieselbe bestehende Bewegungs-Schwelle und überprüfe eine einzelne freie Textkarte. Multi-Select, Marquee, Connectors, Inventar-Drag und Cable-Drag behalten ihre vorhandenen Pfade. Der WinForms-Start-Pass hält die Capture. Verwende die aus Phase 3 zu extrahierende Ziel-Pass-Projektion (halb offene Monitorgrenzen und Taskbar-Ausschnitt) für Hover und Release. Die Sperrprüfung nutzt die bestehenden Editor-, Modal-, Input- und Kamerasignale. Sie lässt den eigenen aktiven Selection-Drag zu. `CanvasInputSuspended` enthält diesen Drag bereits und darf deshalb hier nicht pauschal den Kandidaten ausblenden.
- **Proximity.** Im Ziel-Pass den Pointer in DIPs gegen die sichtbare, freie Tray-Fläche prüfen. Außerhalb des Trays gilt ein maximaler Abstand von 24 DIPs zum Rechteck, sofern das verschobene Notiz-Rechteck das um 24 DIPs erweiterte Tray schneidet und der nächste Punkt im Tray noch sichtbar ist. Der kleinste Abstand gewinnt. Bei Gleichstand gilt die Zeichenreihenfolge. Ein direkter Treffer auf ein Card-Body oder Chrome überstimmt einen bloß nahen Tray-Kandidaten. Vorschau und Drop benutzen dieselbe Klassifikation und denselben letzten Szenenstand. Der Host merkt den angezeigten Tray-Key, um einen zwischen Vorschau und Release ungültig gewordenen Drop zu erkennen.
- **Ein Release, ein Ergebnis.** `MoveSelection` prüft SIM-Docking vor dem vorhandenen Prompt-Zweig. Ein direkter oder gültiger Nähe-Treffer auf ein freies Tray wird exklusiv als Docking behandelt. Direkter Body-Treffer ohne sichtbaren Tray am Pointer sowie ein Release ohne Tray-Bezug behalten die bestehende Prompt-/Move-Logik. Ein belegtes Tray, ein inzwischen ungültiges Ziel oder eine ungültig gewordene Quelle konsumiert einen bereits auf das Tray gerichteten Drop ohne Edit und ohne Prompt. Bleibt der Release im zuletzt angezeigten Aktivierungsbereich, gilt eine zwischenzeitliche Änderung der Tray-Position, Belegung oder Verfügbarkeit als ungültiger Tray-Drop. Normale Pointer-Bewegung auf den Card-Body bei unverändertem Ziel wird nach der Body-Regel behandelt. Ein Release außerhalb des gemerkten Aktivierungsbereichs wird neu geroutet. Ein passiver Bereich auf einem Node kann den normalen Move übernehmen, aber keinen darunterliegenden Prompt auslösen. Außerhalb des Canvas oder unter blockierender UI entsteht kein Tray- oder Prompt-Commit. Inventar-Empfang hat weiterhin seine native Priorität. Erneute Klassifikation beim Release benutzt Pointer, sichtbare Projektion und Dokumentzustand. [Phase-3-Ziel-Pass](../../Source/Overlays/Overview/OverviewManager.AgentPlugs.cs#L153) · [Pointer-Einstieg](../../Source/Overlays/Overview/OverviewManager.Pointer.cs#L134) · [Selection-Commit](../../Modules/CanvasView/CanvasSelection.cs#L148) · [Inventar-Priorität](../../Source/Overlays/Overview/OverviewManager.Pointer.cs#L265)

#### 4.4.3 Docking, Tray-Painter und gemeinsamer Einzug

- **Docking-Transaktion.** `AgentCardController.TryDockTextCard(AgentCableKey tray, CanvasAnnotation expectedTextCard)` überprüft vor dem Edit Owner und Desktop, zulässiges Kind, weiterhin offenen und deployed Slot, freie Kachel und dieselbe noch freie Quellkarte. Der Host prüft zusätzlich Sichtbarkeit und erwartete Ziel-Pose. Speichere ausschließlich den Slot-Link in einem dokumentierten Undo-Schritt. Die Notiz behält ID, Inhalt, Stil, freie Bounds und Pfeilbeziehungen. Der bestehende `Changed`-Pfad publiziert die versteckte freie Karte und die belegte Kachel zusammen. Der Host konsumiert das Docking-Ergebnis vor der Prompt-Logik.
- **Painter und Feedback.** Die passive Darstellung bleibt auf `OverviewAnnotationSurface`. Die freie Kachel behält ihren gestrichelten Rahmen. Der einzige gültige Hover-Kandidat erhält einen Plug-farbigen Halo, eine dekorative Skalierung von maximal 1,03 um die Mitte und einen Marching-Ants-Rahmen mit 4-DIP-Strich und 3-DIP-Lücke. Die Phase läuft mit 40 DIPs/s auf dem vorhandenen gemeinsamen Frame-Zeitstempel. Hit-Geometrie bleibt bei 1,00. ReduceMotion und LowQuality zeigen einen stehenden Akzent. Der Snapshot trägt den Kandidaten nur auf dem Ziel-Pass. `HasAnimatedContent` fordert Ticks lediglich während eines sichtbaren, gültigen animierten Highlights an. Drop, Escape, Capture-/Fokusverlust, Modus-/Desktopwechsel, verdeckende UI und Wechsel aus dem Bereich löschen Kandidat und Timer-Bedarf. Der letzte Frame zeichnet den normalen Rand.
- **Belegtes Tray.** Zeichne den Textauszug links mit einer 3-DIP-Akzentleiste in der Plug-Farbe. Verwende den gemeinsamen Text-Renderingpfad, begrenze den Preview-Text auf zwei Zeilen mit Ellipse und clippe an die Inhaltsfläche. Die Bedienflächen haben feste Bounds. Der Auswurfbereich liegt rechts bei `(tray.Right−24, tray.Top+4, 20, 22)` DIPs. Der übrige Inhaltsbereich öffnet den Editor. Die ganze Node-Zeichnung einschließlich Vorschau und Eject verwendet die vorhandene gemeinsame `AgentCablePose`, denselben Anker und `Trim` als Opazität. Gear-Stagger und 240-ms-Pill-Auslauf verschieben und blenden Kabel, Node und eingesetzte Karte zusammen. Während des Einzugs sind die Aktionen gesperrt. Der freie Textkartensatz bleibt verborgen. Wiederöffnen oder Re-Deployment zeigt den belegten Slot am gespeicherten Offset. [Node-Geometrie](../../Source/Overlays/Overview/AgentPlugNodeRenderer.cs#L8) · [Kabel-Endpunkt](../../Source/Overlays/Overview/AgentCableRenderer.cs#L39) · [Pill-Retraktion](../../Source/Overlays/Overview/OverviewManager.AgentPlugs.cs#L409) · [Gemeinsamer Timer](../../Source/Overlays/Overview/OverviewManager.Frames.cs#L17)

#### 4.4.4 Inline-Editor und Auswurf

- **Tray-Klick.** Route unmodifiziertes Links für sichtbare belegte Trays im Host nach den bestehenden Modal-, Editor-, Live-Input- und Pan-Guards. Card-Body und Chrome behalten ihre Zeichenpriorität. Eject-Hit gewinnt vor dem Textbereich. Der erste Klick im Textbereich öffnet den Editor über den bestehenden asynchronen Edit-Queue-Pfad. Ein Doppel-Klick öffnet nur dieselbe Session und löst keine zusätzliche Textplatzierung, Mission-Aktion oder Fensternavigation aus. Konsumiere die zweite Down-/DoubleClick-Meldung derselben Tray-Aktion auch nach Eject. Die Capture bleibt bei der vorhandenen Host-Route.
- **Editor-Sitzung.** `QueueDockedTextEdit(AgentCableKey tray, Guid noteId, OverviewOverlay pass)` verwendet die vorhandene `_annotationEditGeneration` und prüft Desktop, Owner, Slot, Notiz und Tray-Sichtbarkeit erneut vor Öffnen und Save. `AnnotationTextEditor.SetPlacement` erhält einen optionalen visuellen Anker an der Tray-Oberkante auf dem Klick-Pass. Rechne die Oberkante über `view.LocalToWorld(view.DipToLocal(tray.TopLeft))` um. Bei einer erneuten Layout-Publikation wird ein weiterhin sichtbarer Editor-Anker neu projiziert. Die gespeicherte Notiz-Geometrie dient weiterhin als Grundlage für Layout und Text-Fit. Verwende den vorhandenen WPF-Editor mit Toolbar, Dictation, Working-Area-Clamps und etabliertem Z-Order-Pfad. Die Notiz bleibt außerhalb der freien Auswahl und Darstellung. Während der Session unterdrückt der aktive Editor die kompakte Textvorschau im Tray. Speichere aus der Editor-Sitzung nur Text und Stil auf dem bestehenden Original und berechne einen nötigen Text-Fit aus den freien Bounds. Der Tray-Anker bleibt reine Präsentationsgeometrie. Escape verwirft die Änderungen. Ein bewusst leer gespeicherter Inhalt entfernt die Notiz gemäß bestehender Editor-Semantik und räumt Slot und Connectoren atomar auf. Nur eine gültige Session mit ihrem erwarteten Original darf schreiben. Bei programmatischem Einzug, Entfernen, Desktop-/Moduswechsel oder Dispose schließt der Host eine ungültig gewordene Session vor der Veröffentlichung des neuen Frames. [Editor-Queue](../../Source/Overlays/Overview/OverviewManager.Annotations.cs#L431) · [Editor-Projektion](../../Source/Overlays/Overview/AnnotationTextEditor.cs#L359) · [Modal-Guard](../../Source/Overlays/Overview/OverviewManager.Peek.cs#L30)
- **Eject-Transaktion.** `TryEjectDockedTextCard(AgentCableKey tray, Guid expectedNoteId, CanvasPoint freeOrigin)` prüft eine weiterhin bestehende Belegung vor der Änderung. Die Host-Geometrie probiert rechts, links, unten, oben mit 12 DIPs Abstand zum gesamten Node. Bevorzuge eine endliche Position innerhalb der sichtbaren Working Area, danach eine positionierbare Nachbarfläche außerhalb des sichtbaren Ausschnitts. Behalte Größe und Orientierung der Original-Bounds durch Translation und prüfe die üblichen World-Grenzen. Gibt es keinen gültigen Nachbarpunkt, verwende die zuletzt freien Bounds. `ApplyBatch` übernimmt Link-Löschung, Translation und nötige Connector-Endpunkt-Updates zusammen. Undo dockt die Notiz wieder an und stellt die freien Bounds vor Eject wieder her. Kein Dokumentzustand zeigt gleichzeitig eine frei selektierbare und angedockte Kopie.

#### 4.4.5 Verifikation

Reine Tests decken Docking-Graph, Migration, History und Drop-Entscheidung ab. STA-Tests prüfen Render-Passung, Eject-Region, Clipping und statisches Feedback bei ReduceMotion. Die `NativeRendering`-Integration verwendet die vorhandenen WinForms- und WPF-Einstiegspunkte. Prüfe einen Selection-Drag in ein leeres und in ein belegtes Tray, eine direkte Body-Prompt-Alternative, Editor/Cancel/Save, Eject/Undo und den gemeinsamen Einzug. Verwende deterministische Pass-Bounds für gemischte DPI und negative Monitor-Ursprünge nach dem Phase-3-Testmuster. Liefere fokussierte und vollständige Release-TRX über `Tools/Run-Tests.ps1` unter `Global\CanvasWindowComposer.Tests` im isolierten Worktree. Frühere Phasen-Ausnahmen gelten für ihre jeweilige Freigabe. [Native Pass-Tests](../../Tests/AgentCableOverviewIntegrationTests.cs) · [Texteditor-Integration](../../Tests/AnnotationOverviewIntegrationTests.cs) · [Runner](../../Tools/Run-Tests.ps1#L39)

```powershell
dotnet restore CanvasDesktop.slnx --locked-mode
dotnet build CanvasDesktop.slnx -c Release --no-restore
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -NoBuild -NoPrompt -Filter 'FullyQualifiedName~AgentPlugDock|FullyQualifiedName~AgentPlugTray|FullyQualifiedName~AgentPlugDropZone|FullyQualifiedName~AgentPlugStateTests|FullyQualifiedName~AgentCable|FullyQualifiedName~AgentCardRefactoringTests|FullyQualifiedName~AgentPromptDropTests|FullyQualifiedName~CanvasSelection|FullyQualifiedName~AnnotationPersistenceTests|FullyQualifiedName~AnnotationOverviewIntegrationTests|FullyQualifiedName~AnnotationTextReviewRegressionTests|FullyQualifiedName~CanvasLayerCoordinatorTests|FullyQualifiedName~CanvasPeekIntegrationTests|FullyQualifiedName~CanvasPeekPolicyTests|FullyQualifiedName~UnifiedDockTests|FullyQualifiedName~UnifiedCanvasControlTests'
powershell -NoProfile -ExecutionPolicy Bypass -File Tools\Run-Tests.ps1 -Configuration Release -NoBuild -NoPrompt
```

---

### Phase 5: Kontext-Radius-Modal (Lupe) & gefrorener JSON-Kontext-Snapshot
- **Ziele:**
  - Klick auf die Lupe am Kontext-Satelliten startet `AgentContextRadiusSession` (in `HasBlockingModalOrDropdownUi` registriert).
  - **Frei positionierbar:** Mittelpunkt kann per Drag verschoben werden (Standard: Notizbrett oder Card).
  - **Radius-Anpassung:** Mausrad (vor Zoom abgefangen) und Pfeiltasten (Up/Down) vergrößern/verkleinern den Radius (`[120 .. 8000]` Units).
  - **Sichtbarkeit:** Der Radius-Kreis ist nur während der Session, bei Hover über Notizbrett/Lupe oder bei ausgefahrenen Plugs sichtbar; im Ruhezustand unsichtbar.
  - **Gefrorener Snapshot:** Bei Enter/Klick auf „Übernehmen“ liest `AgentContextExtractor` alle Textkarten, Platzhalter (inkl. URL, Title, Path) und Zonen im Bereich aus und speichert das Ergebnis als `FrozenContext` im Slot. Es bleibt solange fixiert, bis am Radius-Modal explizit eine Neuwahl bestätigt wird.
- **Verifikation:**
  - `AgentContextExtractorTests.cs` (Snapshot-Generierung, Zentrum- & Radius-Änderung, Tastatur/Mausrad-Steuerung, Snapshot-Einfrieren).

---

### Phase 6: Agent-Runtime-Integration & Live-Nachsenden
- **Ziele:**
  - `AgentPromptAssembler.cs` fügt beim Agent-Start oder Prompt-Versand die Sektionen zusammen:
    - `[ROLE]` (aus SIM-Kachel Rolle)
    - `[RULES & PROHIBITIONS]` (aus SIM-Kachel Regeln)
    - `[CONTEXT NOTES]` (aus SIM-Kachel Kontext)
    - `[CANVAS SPATIAL CONTEXT JSON]` (aus gefrorenem Snapshot)
    - `[TASK]` (eigentlicher Benutzerprompt)
  - `IKnowledgeBrainProvider` + `NullKnowledgeBrainProvider` als sauberer Erweiterungspunkt.
  - **Live-Session-Update:** Wenn `IsAgentSessionLive == true` und Plugs/Kontext verändert werden, erscheint an der Karte eine Aktions-Pille (*„Kontext geändert · An Agenten nachsenden“*), die den aktualisierten Block per `HerdrSessions.SendPrompt` ins laufende Terminal einspeist.
  - Mission Control Inspector Aktualisierung.
  - Vollständiger Release-Build und Testlauf unter der benannten Mutex (`Tools\Run-Tests.ps1`).
- **Verifikation:**
  - `AgentPromptAssemblerTests.cs` & `AgentLiveContextUpdateTests.cs`.
  - Gesamtsuite via `Tools\Run-Tests.ps1 -Configuration Release -NoPrompt`.

---

## 5. Programmer-Checkliste für Phase 1

| Schritt | Dateien & Aufgaben | Akzeptanzkriterien |
| :--- | :--- | :--- |
| **1** | `Modules/CanvasView/AgentCards/AgentPlugModels.cs`, `Annotations.cs` | Immutable `AgentCardPlugsState`, defensive Kopien, `[JsonIgnore(Condition = WhenWritingNull)]`. Validierung in `AnnotationDocument.Validate` (Owner entspricht Card-Prädikat, max. 4 eindeutige Slots, endliche Offsets/Radien, Schutz gegen null-Slots/ungültige Enums). Reihenfolge-unabhängige Value-Equality: No-Op-Edits verändern `Revision` und History nicht. Bestehende `annotations.json` laden unverändert. |
| **2** | `Source/Overlays/Overview/AgentCardLayout.cs` | Shared DIP-Geometrie für Controls. Behebt den DPI-Bug in `TryHandleAgentCardClick` durch `pointer.View.LocalToDip(pointer.Position)`. Überlappungsfreie Schwellenwerte (`Width >= 160 && Height >= 50` für Steuerleiste, `Height >= 75` für Telemetry, `Height >= 105` für Environment, `Height >= 135` für Toggle, `Height >= 180` für Drawer). Disjointness-Unit-Tests für alle Controls. |
| **3** | `Source/Overlays/Overview/AgentCardChromeRenderer.cs`, `AgentSatellitePillRenderer.cs`, `MissionCardLayer.cs` | Reines Rendering extrahiert. Einmalige Projektion via `WorldToDip`. Kompakte Pille bei World-Height <= 60. Vorhandene Zeichen- und Layer-Tests bleiben grün. Geprüft bei 100% und skaliertem DPI sowie negativem Monitor-Ursprung. |
| **4** | `Source/Overlays/Overview/AgentCardController.cs`, `OverviewManager.Missions.cs` | Card-Query (inkl. 6×4 DIP Culling), Hit-Test, Profilwechsel (Avatar vs Menü), Größenskalierung (Obstacle-Ausschluss von `cardId`, Terminal-Cleanup vor Bounds-Änderung) und Spawning (Obstacle-Ausschluss von `parentCardId`) in Controller verlagert. `OverviewManager` behält Methoden als Adapter. Host behält Window/Dialog/Polling-Hoheit. |
| **5** | `Tests/AgentCardRefactoringTests.cs` & Gesamttestlauf | Neue Unit-Tests für Persistenz (v1-Kompatibilität, Backup, Validierung, No-Op), Controller und Renderer (Disjointness, Culling, DPI). Fokussierte Suite und nicht-native Phase fehlerfrei. Vollständiger Release-Lauf unter Mutex mit ausschließlich den [akzeptierten nativen Baseline-Fehlern aus §1.5](#15-implementierungsfreigabe-und-native-baseline-ausnahme). |

---

## 6. Programmer-Checkliste für Phase 2

| Schritt | Dateien und Vertrag | Abnahme |
| --- | --- | --- |
| **1. Persistiertes Ziel und Pill** | `Modules/CanvasView/AgentCards/AgentPlugModels.cs`, `Modules/CanvasView/Annotations.cs`, `Source/Overlays/Overview/AgentCardController.cs` und `AgentCardLayout.cs`. `CompactCardWorldHeight`, `NormalizeCompactAgentPlugs()` und `SetPlugsExpanded(Guid, bool)` nach §2.1 ergänzen. | `Tests/AgentPlugStateTests.cs` deckt Legacy-JSON mit fehlendem Zustand, Persistieren und Undo/Redo eines einzelnen Toggles, No-Ops und fremden Desktop ab. Pill bei genau 60 gegenüber einer Vollkarte darüber, Normalisierung bestehender Daten, direkte und Batch-Schreibpfade, Slot-Erhalt, Terminal-Cleanup vor Resize sowie Wiedervergrößerung bleiben geprüft. |
| **2. Gemeinsame DIP-Geometrie und Painter** | `AgentCardLayout.cs`, neuer `AgentPlugRenderer.cs`, `MissionCardLayer.cs`; `PlugGearRect`, Socket-Mittelpunkte/Beschriftungen und visuelle Gesamtbounds aus demselben Layout beziehen. Auf Endzuständen getrennt von der Zeitlogik zeichnen. Vorhandenen Body-Clip in `AgentCardChromeRenderer.cs` erhalten. | `Tests/AgentPlugLayoutTests.cs` prüft 160×50-Grenze, alle Uhrpositionen, Farben und disjunkte Control-Rechtecke für minimale und normale Größen. STA-Zeichnung prüft 0°/90°, Gear außerhalb des Body-Clips, Viewport-Clip, sichtbares Außen-Chrome bei ausgeblendeter Body-Fläche sowie unveränderte Mini- und Pill-Zeichnung. |
| **3. Zeitsegmente und Renderbedarf** | Neuer `Modules/CanvasView/AgentCards/AgentPlugAnimationState.cs` mit `Retarget`, `Sample` und `IsAnimating`; neuer Host-Partial `OverviewManager.AgentPlugs.cs` für Übergänge je Karte. Lifecycle-Hooks in `OverviewManager.Annotations.cs` und `OverviewManager.Zones.cs`, Renderbedarf über `MissionCardLayer.HasAnimatedContent` und `OverviewAnnotationSurface.Update`. | `Tests/AgentPlugAnimationTests.cs` prüft 0/65/130/195/375 ms, 180-ms-Gear, Overshoot-Grenze, Richtungswechsel ohne Sprung und snap bei ReduceMotion, Kamerabewegung oder Pill. Prüfe erste und letzte Invalidierung, übereinstimmendes Sampling über mehrere Pässe, Loslassen gelöschter Übergänge und fehlende fortlaufende Plug-Invalidierung in geschlossener und geöffneter Ruhe. |
| **4. Host-Routing und Tooltip** | `AgentCardController.HitPlugChrome` und `OverviewManager.AgentPlugs.cs`; in `OverviewManager.Missions.cs`/`OverviewManager.Pointer.cs` Gear-Down, Doppelklick und Hover routen. In `OverviewManager.cs` und `OverviewManager.Peek.cs` Lifecycle bzw. Modal-Guard anbinden. Passbezogenes Hover-Ziel in `OverviewAnnotationSnapshot` und Tooltip-Zeichnung im `MissionCardLayer`/`AgentPlugRenderer`. | `Tests/AgentPlugInputTests.cs` prüft Hit-/Zeichenreihenfolge überlappender Karten, Scroll-/Space-/Modifier- und Modal-Priorität, passive Sockets und durchgereichte Body-Aktionen. Prüfe bei 100 % und 150 % DPI mit negativem Monitor-Ursprung, Hover-Nachricht und Clamping an allen Viewport-Rändern, Monitorwechsel sowie Löschen bei Pan/Zoom, Leave, Capture- und Fokusverlust. |
| **5. Host-Integration und Release-Abnahme** | `Tests/AgentPlugOverviewIntegrationTests.cs` unter `NativeRendering`; normaler Overview-Pass mit bestehender WinForms-/WPF-Ereignisroute und den Befehlen aus §2.5. | Prüfe außen liegenden Gear-Hit, genau eine Mutation beim Doppelklick, passende Hover-Invalidierung und unveränderte Fenster-/Canvas-Weiterleitung. Liefere fokussierten und vollständigen Release-TRX-Lauf unter dem Test-Mutex zur Code-Review. |

---

## 7. Programmer-Checkliste für Phase 3

| Schritt | Dateien und Vertrag | Abnahme |
| --- | --- | --- |
| **1. Physik und Kurvenabtastung** | Neuer `Modules/CanvasView/AgentCards/AgentCablePhysics.cs` mit `Reset`, `Advance`, `CurrentCurve` und `IsSettled`. Implementiere Dämpfung, Spannungsprofil, festen Zeitschritt und Stop-Regeln aus §3.2. | `Tests/AgentCablePhysicsTests.cs` prüft feste Endpunkte und Bézier-Mittelpunkt, Vorzeichen und Größenordnung des Durchhangs, vertikale und degenerierte Kurven, Bewegung beider Anker, Rückkehr zur Ruhe, begrenzte Schritte bei Pause und Wiederholung desselben Zeitstempels. |
| **2. Deployment-Mutation und Tool** | Neuer `Modules/CanvasView/AgentCards/AgentPlugCanvasTool.cs` und `AgentPlugDragSource`. `AgentCardController.TrySetPlugDeployment(source, dropWorld)` schreibt über das bestehende Modell. `CanvasToolController` erhält die Candidate-Überladung und `OwnsTool`. | `Tests/AgentCableAndToolTests.cs` sowie `CanvasToolControllerTests.cs` prüfen 4-DIP-Schwelle, passende/sekundäre Releases, Clear-before-Commit, gültigen Spawn, Umsetzen ohne Duplikat, Return, konkurrierende und unabhängige Edits, Abbruch ohne Mutation, Erhalt anderer Slotfelder, Undo/Redo und Version-1-Roundtrip. |
| **3. Kabel und vier Node-Painter** | Neue `Source/Overlays/Overview/AgentCableRenderer.cs` und `AgentPlugNodeRenderer.cs`. `AgentCardLayout.cs`, `AgentPlugRenderer.cs` und `MissionCardLayer.cs` teilen Socket-Daten, Anschluss, Paint Order und Culling. Stelle eine beschnittene Kurve mit dem Node am selben sichtbaren Ende dar. | `Tests/AgentCableRenderingTests.cs` prüft in STA korrekte Quell-/Zielpunkte, Trim/Impulsrichtung, Strichlagen und vier Varianten, passives Hit-Verhalten, Clipping und sichtbaren Pfad oder Node bei offscreen liegender Karte. Die Phase-2-Tooltip- und Layout-Tests bleiben grün. |
| **4. Pointer-Routing, Follow und Retraction** | `OverviewManager.AgentPlugs.cs`, `OverviewManager.Pointer.cs`, `OverviewManager.Tools.cs`, `OverviewManager.Annotations.cs`, `OverviewManager.cs` und `OverviewManager.Zones.cs` für Ownership, Reprojektion, Preview, Escape/Capture-Lifecycle und Dokumentübergänge. `OverviewAnnotationSurface.cs` und `SelectionAnnotationLayer.cs` lesen die gemeinsamen visuellen Bounds. `OverviewManager.Frames.cs` treibt die Cable-Pose auf dem bestehenden Uhrentakt. | `Tests/AgentCablePresentationTests.cs` prüft mit kontrollierter Zeit Card-/Mission-Follow, unveränderten Offset und Commit/Cancel-Handoff, Gear-Stagger und 240-ms-Pill-Auslauf, rasches Undo/Reopen ohne Doppelpose, finalen Frame, begrenzte Pulse und Idle-Stopp. Nebenläufige Desktop-Pässe lesen dieselbe Pose. Reduzierte Bewegung schnappt ein. |
| **5. Native Integration und Release-Abnahme** | `Tests/AgentCableOverviewIntegrationTests.cs` mit `NativeRendering`. Ausführen der Befehle aus §3.4 im isolierten Worktree. | Erzeuge und retrahiere einen Plug auf echten Overview-Pässen. Prüfe gemischte DPI und negativen Monitor-Ursprung, übergreifende Capture, Escape/Leave/Focus, Card-Follow und erhaltene Dokument-Offsets, Gear/Pill und fehlenden zusätzlichen Timer-Bedarf in Ruhe. Liefere fokussierten und vollständigen Release-TRX unter `Global\CanvasWindowComposer.Tests` zur Code-Review. |

---

## 8. Programmer-Checkliste für Phase 4

| Schritt | Dateien und Vertrag | Abnahme |
| --- | --- | --- |
| **1. Docking-Graph und freie Sichtbarkeit** | `Modules/CanvasView/Annotations.cs`, `Modules/CanvasView/AgentCards/AgentPlugModels.cs`, `AnnotationPersistence.cs` und die freien Abfragen in `CanvasAnnotationLayer.cs`, `AnnotationCanvasTool.cs` und den Overview-Partials für Selection, Textbearbeitung, Clipboard, Inventar, Composer und Missions. Docking-Index und gemeinsame Filter aus §4.4.1 verwenden. | `Tests/AgentPlugDockingDocumentTests.cs` prüft Version-1-Laden, Reparatur defekter und doppelter Links, unveränderte übrige Slotfelder, zulässige Desktop- und Kartentypen, atomare Abweisung auf allen Schreibpfaden, Delete und Undo/Redo. Prüfe freie Anzeige, Auswahl, Aktionen und erhaltene Pfeil-Referenzen. Migriere die bestehenden Dummy-Link-Fixtures auf echte Dokumentziele. |
| **2. Geteiltes Tray-Layout und Painter** | Neues `AgentPlugNodeLayout.cs` und Änderungen in `AgentPlugNodeRenderer.cs`, `MissionCardLayer.cs` und `OverviewAnnotationSurface.cs`. Verdrahte Tray-Rechteck, Eject-Bereich, selektiertes Highlight und Vorschau mit der bestehenden `AgentCablePose`. | `Tests/AgentPlugTrayRenderingTests.cs` prüft in STA leere/belegte Kacheln, Akzent, Preview-Clip, Eject-Hit-Rechteck, Brain-Ausschluss, Deckreihenfolge und dieselbe Pose für Kabel, Node und Inhalt bei Gear- und Pill-Einzug. Prüfe 100/150 % DPI, statisches ReduceMotion-Feedback und unveränderte Hit-Geometrie trotz Highlight-Skalierung. |
| **3. Selection-Drag, Proximity und exklusiver Drop** | `Modules/CanvasView/CanvasSelection.cs`, neuer Host-Partial `OverviewManager.AgentPlugDocking.cs`, `OverviewManager.Selection.cs`, `OverviewManager.Pointer.cs`, `OverviewManager.Tools.cs`, `OverviewManager.AgentPlugs.cs` und `AgentCardController.cs`. Teile Ziel-Pass, Tray-Klassifikation und die Mutation `TryDockTextCard`. `OverviewManager.Zones.cs` und `OverviewManager.Frames.cs` publizieren den befristeten Highlight-Bedarf. | `Tests/AgentPlugDropZoneTests.cs` prüft Schwelle, Nähe-, Gleichstands- und Verdeckungsregel, revalidierten Release, belegtes und inzwischen ungültiges Tray, Mehrfachauswahl und Cancel. Prüfe genau einen Docking-Edit, null Prompt-Aufrufe für Tray-Drops und unveränderten Prompt-/Move-Fallback. Bei Ruhe oder Abschluss bleibt kein Highlight-Timer-Bedarf. |
| **4. Belegtes Tray bearbeiten und auswerfen** | `OverviewManager.AgentPlugDocking.cs`, `OverviewManager.Annotations.cs`, `OverviewManager.Pointer.cs`, `AnnotationTextEditor.cs` und `AgentCardController.cs`. Ergänze `QueueDockedTextEdit`, den visuellen Editor-Anker und `TryEjectDockedTextCard` mit transaktionalen Änderungen. | `Tests/AgentPlugTrayEditorTests.cs` prüft korrekte Platzierung und Save auf dem Original, Dialog-Lifecycle, keine freie Auswahl, Klick/Doppelklick, Escape, veraltete Sessions, leeres Save, deterministische Eject-Position einschließlich Canvas-Grenzen und atomaren Eject/Undo/Redo mit Connectors. |
| **5. Native Integration und Release-Abnahme** | Neuer `Tests/AgentPlugTrayOverviewIntegrationTests.cs` unter `NativeRendering`. Führe die Befehle aus §4.4.5 im isolierten Worktree aus. | Prüfe über die regulären Eingabepfade die WinForms-Capture, Single-Note-Drag über die DPI-Naht, Übergang von Proximity zu Docking, Prompt-Alternative, Editor und Eject sowie Rückzug mit belegter Kachel. Liefere fokussierte und vollständige Release-TRX unter `Global\CanvasWindowComposer.Tests` zur Code-Review. |
