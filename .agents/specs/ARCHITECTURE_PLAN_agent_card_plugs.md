# Architektur- & Phasenplan: Agent Card Modularisierung & Plugs-System

> [!NOTE]
> **Phase-0-Triage:** `[TRIAGE: MULTI-AGENT]` (Architect -> phasenweise Programmer <-> Reviewer -> Merger -> Branch Cleaner).  
> **Status:** `REVISED_AFTER_ARCHITECT_REVIEW` (alle 4 Blockierungspunkte des Architect-Reviews aus [.agents/specs/ARCHITECT_REVIEW_phase_1.md](file:///C:/Users/ESCEHA/.gemini/antigravity/worktrees/CanvasWindowComposer/agent_card_plugs_refactoring/.agents/specs/ARCHITECT_REVIEW_phase_1.md) vollständig eingearbeitet).
> **Phase-1-Implementierungsfreigabe:** Commit `54819363681a2b0b308a1139de607e91191feec8` ist mit der nativen Baseline-Ausnahme und der Ablageentscheidung gemäß §1.5 architektonisch freigegeben.

---

## 1. Architekturanalyse & Modularisierungsentscheid

**Ergebnis der Bestandsaufnahme & des Architect-Reviews:**  
Vor der Implementierung der Plugs ist eine saubere Modularisierung der Agent Card in **Phase 1** zwingend erforderlich:

1. **Entflechtung von [OverviewManager.Missions.cs](file:///C:/Users/ESCEHA/.gemini/antigravity/worktrees/CanvasWindowComposer/agent_card_plugs_refactoring/Source/Overlays/Overview/OverviewManager.Missions.cs) (828 Zeilen):**
   Auslagerung aller reinen Card-Operationen (Karten-Query, Hit-Testing, Profilwechsel, Größenskalierung, Subagent-Spawning) in einen fokussierten `AgentCardController`. `OverviewManager` behält die bestehenden Methoden als Adapter bei, um bestehende Host- und Test-Aufrufer nicht zu brechen. Der Host behält die exklusive Hoheit über Win32/WPF-Fenster, Dialoge, Kontextmenüs, Session-Polling, Kameraflüge und Terminal-Overlays.
2. **Kollisionsfreies Layout & Behebung des bestehenden DPI-Bugs:**
   - **DPI-Bugfix:** `OverviewManager.Tools.Pointer` liefert Monitor-Pixel aus WinForms, während `TryHandleAgentCardClick` diese bisher fälschlicherweise direkt mit DIP-Rechtecken verglich. Künftig erfolgt die einheitliche Konvertierung über `pointer.View.LocalToDip(pointer.Position)`.
   - Das Zahnrad wird in Phase 2 als **erhabene Eck-Plakette** außen links oben (`card.X - 6, card.Y - 6, 24×24`) platziert. Dadurch bleibt das interne Layout (Avatar, Titel, Start/Stop, Close) unberührt.
   - Trennung in `AgentCardChromeRenderer` (Card-Body), `AgentSatellitePillRenderer` (Pill), `AgentPlugRenderer` (Sockets, Tooltips), `AgentCableRenderer` (Astroneer-Physik) und `AgentPlugNodeRenderer` (Satelliten-Elemente & SIM-Trays).
   - Anbindung von `HasAnimatedContent` an die Aus-/Einfahr- und Feder-Progress-States (nutzt bestehenden `OverviewAnnotationSurface._glowTimer`).
3. **Typisiertes, immutables Datenmodell auf [CanvasAnnotation](file:///C:/Users/ESCEHA/.gemini/antigravity/worktrees/CanvasWindowComposer/agent_card_plugs_refactoring/Modules/CanvasView/Annotations.cs):**
   Statt flacher Einzelfelder erhält `CanvasAnnotation` ein einzelnes, optionales Value-Record `AgentCardPlugsState? AgentPlugs`. Voll abwärtskompatibel zu bestehenden Version-1-`annotations.json`-Dateien (`JsonIgnoreCondition.WhenWritingNull`). Defensive Kopie und definierte Value-Equality verhindern ungewollte Undo-/History-Mutationen.

---

## 2. Definierte Design-Beschlüsse (Abnahme der Verfeinerungsrunde)

| Aspekt | Getroffene Entscheidung | Technische Umsetzung |
| :--- | :--- | :--- |
| **Karten-Andocken (SIM-Tray)** | Textkarte wird wie eine SIM-Karte in den Rahmen eingelegt; fährt beim Einklappen nahtlos mit ein. Im ausgefahrenen Zustand herausnehmbar (Auswurf-Button) und editierbar. | `DockedTextCardId` wird auf `AgentPlugSlotState` gebunden. Auf dem Canvas wird die Karte ausgeblendet (`hidden`-Filter); die Kachel zeigt Vorschau, Doppelklick öffnet Text-Editor, Eject-Button platziert sie wieder frei neben der Kachel. |
| **Kardinalität pro Slot** | Genau **1 Textkarte** pro Kachel (1:1). Vorbereitet für künftige multimodale Slots (z. B. Bilder, Sound). | `AgentPlugSlotState` hält genau eine `DockedTextCardId`, das Datenmodell und die Kachel-UI sind jedoch als Liste von Slot-Kanälen für spätere Modaliäten erweiterbar. |
| **Kontext-Wahl (Dual)** | Entweder Textkarte einlegen **ODER** frei platzierbarer Radius mit einstellbarem Zentrum. | Der Kontext-Satellit bietet beides: SIM-Kachel für Notizkarte + Lupen-Button. Im Radius-Modal kann sowohl der **Mittelpunkt frei verschoben** als auch der **Radius per Wheel/Pfeiltasten** skaliert werden. |
| **Kontext-Gültigkeit** | Der erfasste Kontext bleibt **eingefroren**, bis am Radius-Modal eine Neuwahl getriggert wird. | Bei Bestätigung des Radius-Modals wird der Snapshot (`AgentContextSnapshot`) erzeugt und serialisiert im Slot hinterlegt. Ein Verschieben der Karte oder Ändern umgebender Notizen ändert den Snapshot erst bei erneuter Bestätigung. |
| **Radius-Sichtbarkeit** | **Nur bei Hover** über dem Notizbrett/Lupe oder solange die Plugs **gerade ausgefahren** sind. | Verhindert visuelles Clutter auf dem Canvas; im Ruhezustand ist der Kreis unsichtbar. |
| **Kabel-Kardinalität** | **1 Kabel** pro Plug-Typ (1:1). | Jeder der 4 Plugs spawnt genau ein Kabel und ein Satelliten-Element. Elemente wandern beim Bewegen der Agent Card mit (`RelativeOffset`), Kabel schwingen per Federphysik nach. |
| **Zahnrad & Satellite-Pill** | **Eck-Plakette** außen links oben (`X - 6, Y - 6`). Plugs & Kabel fahren bei Minimierung zur Pill **automatisch ein**. | Beim Aufruf von `CollapseAgentCard` / Umschalten zur Satellite-Pill (`Height <= 60` in World-Units) wird `Expanded = false` gesetzt und alle Kabel/Elemente fahren sauber ein. |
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
- **Ziele:**
  - Zahnrad als erhabene Eck-Plakette außen links oben (`card.X - 6, card.Y - 6, 24×24`) außerhalb des Card-Clips rendern. Rotiert beim Öffnen/Schließen glatt um `90°`.
  - Hit-Testing für das Zahnrad wird separat vor dem Card-Body-Clip ausgewertet.
  - 4 Sockets im Uhrzeigersinn an den Kanten platzieren:
    1. **12 Uhr (Oben-Mitte):** Job-/Rollenbeschreibung (`Role`, `#F59E0B`)
    2. **3 Uhr (Rechts-Mitte):** Kontext (`Context`, `#10B981`)
    3. **6 Uhr (Unten-Mitte):** Knowledge Brain (`KnowledgeBrain`, `#8B5CF6`)
    4. **9 Uhr (Links-Mitte):** Regeln & Verbote (`Rules`, `#EF4444`)
  - Stagger-Animation (`AgentPlugAnimationState`):
    - **Öffnen:** `Role -> Context -> KnowledgeBrain -> Rules` nacheinander im Uhrzeigersinn (~65 ms Versatz, Ease-Out-Back).
    - **Schließen:** `Rules -> KnowledgeBrain -> Context -> Role` in umgekehrter Reihenfolge gegen den Uhrzeigersinn.
  - Bei Satellite-Pill (`Height <= 60` in World-Units): Plugs und Kabel automatisch einfahren.
  - Hover-Tooltip direkt auf `OverviewAnnotationSurface` (keine fremden HWNDs).
  - 60-FPS-Timer-Anbindung über `OverviewAnnotationSurface._glowTimer` nur während aktiver Animation.
- **Verifikation:**
  - `AgentPlugAnimationTests.cs` (Stagger-Sequenz, Zeit-Interpolation, `ReduceMotion`, Pill-Auto-Retract).

---

### Phase 3: Astroneer-Stromkabel & Drag-to-Spawn der 4 Plug-Elemente
- **Ziele:**
  - `AgentCablePhysics.cs`: Dynamische Kettenlinie (Catenary) mit gedämpfter Feder-/Verlet-Physik. Kabel spannt sich straffer bei Distanz. Trimming von `0..1` für das Aus-/Einfahr-Wickeln.
  - `AgentCableRenderer.cs`: Mehrschichtiger Aufbau (Schlagschatten, dunkler Gummimantel, leuchtender Farbkern in Plug-Farbe, animierte Energie-Impulse bei aktiver Belegung).
  - `AgentPlugCanvasTool.cs`: Drag ab Plug-Buchse zieht das Kabel heraus; Drop im Raum setzt `Deployed = true` und speichert `RelativeOffset`. Drop auf Agent Card zieht Kabel ein.
  - Elemente wandern beim Verschieben der Agent Card mit (`card.Bounds.Origin + RelativeOffset`), Kabel schwingen physikalisch nach.
  - 4 Satelliten-Elemente rendern:
    1. **Regeln:** Verbotsschild-Icon + leere gestrichelte Kachel.
    2. **Rolle:** Feder- & Schriftrollen-Icon + leere gestrichelte Kachel.
    3. **Brain:** Brain-Icon + inaktives Dropdown-Platzhalterfeld (*„Knowledge Brain — Modul folgt“*).
    4. **Kontext:** Notizbrett-Icon + gestrichelte Kachel + Lupen-Icon.
- **Verifikation:**
  - `AgentCableAndToolTests.cs` (Kabelkurve, Drag-to-Spawn, Drop auf Card, Mitwandern bei Card-Move).

---

### Phase 4: Textkarten Drag-and-Drop im SIM-Karten-Tray-Verfahren
- **Ziele:**
  - Annäherungs-Visualisierung: Zieht `CanvasSelectionTool` eine Textkarte in die Nähe einer passenden Kachel (`Rules`, `Role`, `Context`), leuchtet die Kachel auf (Marching-Ants-Rahmen, sanfter Halo, Aufskalieren).
  - Drop-Verhalten:
    - Drop bindet `DockedTextCardId = textCard.Id`.
    - Die Textkarte wird auf dem Canvas ausgeblendet (`hidden`-Filter) — sie liegt wie eine SIM-Karte im Fach.
    - Die Kachel stellt die Karte als kompaktes Tray-Modul dar (Textauszug, Akzentleiste).
    - Klick / Doppelklick auf die Kachel öffnet den gewohnten In-Place-Texteditor.
    - Klick auf das Auswurf-Symbol (Eject) entdockt die Karte und platziert sie als normale Textkarte neben dem Element auf dem Canvas.
    - Beim Schließen des Zahnrads fahren Kabel, Element und die eingelegte Karte nahtlos in die Agent Card ein.
- **Verifikation:**
  - `AgentPlugDropZoneTests.cs` (SIM-Docking, Ausblenden auf Canvas, Eject, In-Place-Edit, Schutz gegen gleichzeitigen Prompt-Drop).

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
