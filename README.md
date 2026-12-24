# VoxelBench

## D3 · experimenteller Vergleich

`python3 -B tools/run-d3-diagnostic.py 10` startet die serielle Messung nach
einem Release-Build. Jeder Prozess prüft die veröffentlichten D1-Feldphasen vor
seiner Zeitdiagnose. Das Archiv unter `artifacts/d3-diagnostic/` enthält Rohwerte,
Prüfsummen, Prozesskontext und p50 je Operation. Die Kennzahlen gelten je 48 Lesevorgänge oder Änderungszyklen, je 64×64-Abfrage
oder je Umwandlung. Die Schwellwerte für die adaptive Variante sind experimentell.
Der vollständige Dichteverlauf wird einschließlich Aufbau, Prüfungen und Wechseln
gesondert gemessen. Je Prozess höchstens fünf Stichproben.
Der Instanzverlauf umfasst acht Platzierungen, zehn Änderungen einer Instanz,
Spiegelung und Rücksetzen einschließlich der Kontrollabfragen. Für diesen
synthetischen Fall bedeutet Kante 0, dass keine Chunkgrößen verglichen werden.
Zwei weitere synthetische Fälle verteilen 48 Änderungen kompakt oder verstreut
in einem 64³-Volumen. Ihre Gesamtzeiten enthalten Aufbau und Kontrollabfragen.
Der Läufer deckt Feldzustände ab 48 Einträgen für Zeitdiagnosen ab. Gehaltenen
Speicher schätzt er nach dem M6-Verfahren, Prozessspitzen gelten für den gesamten
Prozess. Die archivierten Einzelwerte und die Speicherschätzung werden mit
`tests/verify-d3-archive.py` unabhängig nachgerechnet. Die Ergebnisse gelten
für die synthetischen Testfolgen und den jeweiligen Build, nicht für eine
allgemeine Formatwahl oder Unity-Bildzeit. Einzel-p95 für kurze Lese- und
Schreibzugriffe, Bereichsabfragen, `convert-full` und die einschlägigen
VA2-Fälle sind für diesen Stand nicht verfügbar. Verworfene Reihen dürfen
nicht als Messwerte oder als Null interpretiert werden.

Die experimentellen Einzelwertläufer unter `tools/run-d3-conversion-p95.py`
bewahren auch abgelehnte Rohdaten. `--range` misst eine Bereichsabfrage je
Intervall; `--range-remaining` ist ausschließlich für die dokumentierte
Fortsetzung des abgebrochenen Vorlaufs vorgesehen und setzt dessen lokales
Statusarchiv sowie den identischen Messbuild voraus. Für jeden Lauf gelten
der vorab festgelegte Messplan und eine bestätigte Qualitätsprüfung.

### D3-Felder · Wechsel zwischen Sparse und aktiven Blöcken

Der Feldversuch prüft ab 4.096 Einträgen, ob ein Verzeichnis direkt
adressierter quadratischer Blöcke wirtschaftlich erscheint. Für Sparse
werden 20 B je reserviertem Dictionary-Platz angesetzt (16 B Eintrag, 4 B Bucket).
Der Ansatz für Blöcke umfasst 96 B Grundkosten, eine Referenz je möglichem
Block und 56 B plus zwei Byte je Zelle für jeden berührten Block. Das sind
Modellwerte für diese .NET-Konfiguration. Der Heap-Versuch prüft gehaltenen
Speicher eines frischen Aufbaus separat. TimedLayout und FreshHeapLayout
in den Fallrohdaten kennzeichnen beim Abstieg mögliche Unterschiede. Das Modell garantiert weder Peak-RAM noch optimale Laufzeit.

Bei Ablehnung folgt die nächste Prüfung bei voller Dictionary-Kapazität.
Dann darf das Blockmodell höchstens 25 % teurer als die vorhandene Tabelle
sein, um einen unmittelbar folgenden Ausbau zu vermeiden. Falls selbst das
zu teuer ist, wird beim nächsten Eintrag mit der neuen Kapazität geprüft.
Bei Rückkehr auf 2.048 Änderungen beginnt ein neuer Zyklus. Bereits aktive Blöcke bleiben
bis zu dieser unteren Grenze bestehen. Ein Wechsel prüft die Belegung zu
diesem Zeitpunkt. Spätere Umverteilungen bei gleichbleibender Gesamtzahl
lösen alleine keine Neubewertung aus. Beim Aufstieg werden nur vorhandene
Sparse-Einträge übertragen. Der Rückweg liest nur belegte Blöcke und
reserviert Platz für die verbleibenden Änderungen. Die 3D-Variante und
die drei festen Vergleichsvarianten behalten ihr bisheriges Verfahren.

Zusatzversuch zur Kostenaufteilung mit identischem Dichteverlauf und je
drei rotierenden Varianten. Der alte Wechsel über die gesamte Fläche,
das direkte Verzeichnis mit festen Schwellen und die neue Belegungsprüfung
laufen getrennt von der regulären D3-v2-Wertung.

```sh
dotnet build experiments/d3-switch/SwitchStudy.csproj -c Release
node "$PHASE_SCRIPT" "$RUN_ID" exclusive --adaptive -- python3 -B experiments/d3-switch/run.py
python3 -B experiments/d3-switch/run.py <Archivpfad>
```

Die Rohdaten erfassen die Dauer des gesamten Verlaufs sowie der Schreibzugriffe
an den tatsächlichen Prüfstellen und an der Rückschwelle. Diese
Teilzeiten enthalten die Zugriffe selbst, verworfene Prüfungen und den
Messaufwand. In summary.json sind ticks, up und down in Nanosekunden
umgerechnet. Der Zusatzversuch dient der Ursachenanalyse. Die fünf
D3-Primärvergleiche und ihre Auswertungsregeln bleiben unverändert.

Seit der zweiten Optimierungsstufe initialisieren zwölf vorgeschaltete
Dichteverläufe alle vier Layouts je Kante in jedem Prozess in derselben
Reihenfolge. Das Feld LayoutWarmups dokumentiert diese Arbeit außerhalb
der Messwerte. Die Warm-ups je Fall und die Rotation der eigentlichen
Messungen sind unverändert. Damit hängt der erste Aufruf gemeinsamer
Funktionen nicht mehr von der Startposition im Versuchsplan ab.

### Messverfahren v2 für #1171

Der versionierte Plan `tools/measurement-plan-v2.json` gilt für den D3-Lauf mit
zehn Stichproben und für die vollständige VA2-Matrix. Der Runner kopiert ihn
mit SHA-256 vor der Kalibrierung ins Kontrollarchiv. Historische Zeiten und
neue Zykluszeiten dürfen nicht als dieselbe Messgröße verglichen werden.

* Für eine vorab festgelegte Bestätigung mit höherer Präzision kann D3 mit
  `python3 -B tools/run-d3-diagnostic.py 10 --two-blocks` gestartet werden.
  Das Kontrollarchiv hält diese Wahl vor der Kalibrierung in `plan.json`
  fest. Nur bei voller Freigabe werden beide v2-Blöcke ausgeführt. Die
  Zwischenprüfung nach 12 Prozessen bleibt erhalten. Maßgeblich sind alle
  24 Prozesse gemeinsam, unabhängig von der ersten Effektentscheidung.
  Bei zwölf Paaren reicht das simultane Vorzeichenintervall vom kleinsten
  bis zum größten Quotienten, bei 24 vom fünften bis zum zwanzigsten.
  Kein dritter Block. Sicherheits- und Korrektheitsprüfungen bleiben aktiv.
  Ohne Option gilt das bisherige adaptive Verfahren.
* Bei Änderungen umfasst eine Einheit Aktion und Wiederherstellung. D3 write48
  schreibt und restauriert 48 Werte, reset48 entfernt und restauriert sie,
  insert48 fügt sie ein und entfernt sie wieder. Bei VA2 gilt das analog für
  die jeweilige Editierfolge. Es wird keine geschätzte Resetzeit abgezogen.
* Feste Gruppengrößen je Operation und Eingabeklasse sind für alle Varianten
  identisch. Zeit und Allokationen im Roharchiv gelten für den ganzen Block.
  In der Auswertung wird beides durch Batch geteilt. Die Maxima der Allokationen
  sind Maxima der Blockmittel. Pro Prozess wird die kleinste positive Differenz
  aus 8192 Stopwatch-Abfragen erfasst. Unter 50 solchen Schritten oder 2 µs
  scheitert die Rohprüfung. Kurze Operationen erhalten bis zu 1024 Wiederholungen.
* D3 vergleicht Adaptive mit Sparse, Blocks und Full im vollständigen Dichteverlauf
  und mit Sparse bei read48 und write48 in compact und scatter (Phase 0).
  VA2 vergleicht Active mit Sparse bei Idle und Water auf Block48 und Spread48,
  sowie Masks und Groups jeweils mit Field bei Repair in allen zwölf B1-Welten.
* Alle drei Kanten werden gleich gewichtet. Je unabhängigem Prozess werden
  die Fallmediane geometrisch gemittelt und die beiden Formate gepaart.
  Effekt ist der Median der Zeitquotienten Alternative / Referenz. Die exakten
  Vorzeichenintervalle berücksichtigen alle neun Effekte und zwei mögliche
  Auswertungen per Bonferroni bei 5 % Familienfehler unter unabhängigen Starts.
  Ein Intervall vollständig unter 0,95 oder über 1,05 zeigt einen praktisch
  relevanten Unterschied. Vollständig innerhalb dieses Bereichs gilt die
  vorab gewählte Toleranz als eingehalten. Sonst bleibt die Richtung offen.
* CV, Trends und Lastverdacht gelten für beide Seiten, den Quotienten und die
  Gesamtdauer. Relative Intervallhalbbreite über 10 % sperrt das Ergebnis.
  In full folgt bei Warnungen oder CV über 5 % ein einziger Zusatzblock.
  Danach bleibt bei höchstens 10 % CV ohne Warnung eine eingeschränkte Wertung
  möglich. Auffällige Einzelzellen bleiben als explorative Befunde erhalten.
  Es gibt keine Freigabe aller Einzelzellen aus dem Primärurteil. Fehler bei
  Korrektheit, Zeitauflösung, Last oder Bindung entwerten weiterhin die Reihe.
  Smoke und einzelne VA2-Welten dienen nur der Diagnose.
* `python3 -B tests/verify-adaptive-archive.py <D3-Pfad> <VA2-Pfad>` prüft
  die gepaarten Effekte und Intervalle und spielt die archivierten Prozessdaten
  offline mit simulierter Last ab. Der CTF-Vertrag bleibt auf Version 1.

### Gemeinsamer Messvertrag v1 für D3 und VA2

Nach dem Release-Build die beiden Programme einzeln aus dem Repository starten.
Unter CTF die vom Worker bereitgestellten Werte für Helfer und Run verwenden.

```sh
node "$PHASE_SCRIPT" "$RUN_ID" exclusive --adaptive -- python3 -B tools/run-d3-diagnostic.py 10
node "$PHASE_SCRIPT" "$RUN_ID" exclusive --adaptive -- python3 -B experiments/va2/run.py matrix
```

Der Host verantwortet Lastfenster und Prozessbindung. Nur bei vollständig fehlenden
CTF-Messvariablen gilt der lokale Modus mit demselben Python-Aufruf ohne Helfer.
Acht Proben im Abstand von fünf Sekunden, Median höchstens 50 %, höchstens
eine Spitze über 75 %, zwei Kerne frei, keine erkannten kritischen Druck- oder
Thermiksignale. Die geglätteten ps-Werte ohne eigenen Prozessbaum sind eine
Näherung. Der lokale Modus kennt keine CTF-Warteschlange. Maximal 30 Minuten.
Die gemeinsame Dateisperre umfasst Vorprüfung, Messung und Abschluss. Bei
Belegung, ungültigem Vertrag oder Störung endet die Sitzung mit Exit 75.

Ein eigener Prozess wärmt vor. Vier Kalibrierungen prüfen die Gesamtdauer
mit D3 n=1 bzw. VA2 smoke, höchstens 5 % Stichproben-CV. Je zwölf D3- oder
VA2-Starts rotieren dann die Reihenfolge vollständig. Nur full erlaubt je
Abschnitt einen Zusatzblock nach fünf Sekunden. Beide Blöcke gehen gemeinsam
in die Auswertung ein. Keine externe Wiederholung oder Wahl einzelner Sieger.
`control.json` verweist auf Status, Ereignisse und Blockstatistiken unter
`artifacts/measurement-control`. Rohdaten einschließlich Kalibrierung bleiben erhalten.
Alte Fünferarchive behalten ihre historischen Kennzahlen.

Die Laufzeitdiagnose verwendet Prozessmediane, MAD, Stichproben-CV, zweiseitige
verteilungsfreie Medianintervalle (mindestens 95 % marginal, unabhängige Starts
vorausgesetzt) und gepaarte Quotienten zum ersten Format. Kein simultaner
Signifikanznachweis über alle Fälle. p95 ab 100, p99 ab 500 unabhängigen Starts.
3/5/10 % sind vorläufige CV-Grenzen für Laufzeiten. Trend ab |r| ≥ 0,75 und
mehr als 5 % linearer Drift, Lastverdacht ab |r| ≥ 0,75 bei mindestens zehn
Prozentpunkten Lastspanne und CV über 3 %. Ausreißer über 3,5 skalierte MAD
bleiben enthalten. Die v2-Freigabe bezieht sich ausschließlich auf die vorab festgelegten Vergleiche. Speicher und Allokationen werden getrennt geprüft.
Bei CTF zählt zusätzlich die Abschlussbestätigung des Hosts. Für Unity-Player
bleibt der gesonderte Preflight in tools/unity_host.py bestehen.

`python3 -B tests/verify-d3-archive.py <Archivpfad>` rechnet p50 und
Allokationsmediane aus den archivierten Einzelwerten unabhängig nach. Mit
`python3 -B tests/verify-d3-diagnostic.py` lässt sich diese Prüfung ohne
Leistungsdaten anhand künstlicher Reihen kontrollieren.

Die .NET-10-CLI importiert pro Aufruf entweder eine vollständige JSONL-Datei des
VoxelNexus-Runners für Full/Flex-Konvertierungen (#414), ein geprüftes
[BenchmarkDotNet-Paar](#chunk-vergleich), die [vollständige Matrix](#vollständige-matrix)
oder Messdaten aus dem [Langprofil](#langprofil-und-wiederholbarkeit)
für BinaryChunk und FullChunk&lt;bool&gt;.
Das separate [Speicherprofil](#speicherprofil) vergleicht Binary/Full für bool
und Full/Flex für uint32.
Ein Smoke-Lauf prüft die Messkette.
Er erlaubt keine Aussage zur Release-Performance.

## Schnellstart

Im Repository-Stamm mit .NET SDK 10 ausführen. Die CLI nutzt die Standardbibliothek,
die Tests benötigen xUnit und das Test-SDK.

```bash
dotnet build VoxelBench.slnx -c Release
dotnet test VoxelBench.slnx -c Release --no-build
dotnet run -c Release --no-build --project src -- import /pfad/zum/lauf.jsonl
```

Die letzte Ausgabezeile nennt den Bericht. Jeder erfolgreiche Import erhält unter
`artifacts/runs/<ID>/` eine unveränderte `raw.jsonl` und eine `report.txt` mit SHA-256,
UTC, Quellständen und Umgebung. Auch erneutes Einlesen erzeugt eine neue ID.
Build- und Laufdaten unter `artifacts/` bleiben lokal. Ungültige Eingaben liefern
Exitcode 1, falsche Argumente 2. Die Eingabedatei bleibt erhalten.

Optional folgen nach dem Dateinamen die Buildkonfiguration des **Messprogramms**
(Release oder Debug) und der physische RAM des **Messrechners** in Bytes.
Ohne diese Angaben steht dort k.A. Das gilt auch für fehlende Herkunftsdaten.
Der Runner liefert keinen Seed. Beim geprüften Quellhash wird der feste Hash-Seed
`0x4142026` für Random, Organic und Destroyed aus `ConversionData.Value` zugeordnet.
Homogeneous verwendet keinen Seed.

## M1 · Weltposition und Zelladresse

Der Laborbefehl `m1` berechnet die folgende Grenztabelle. Nach dem Release-Build
im Repository-Stamm ausführen. Die Ausgabe verwendet einen Dezimalpunkt.

```bash
dotnet run -c Release --no-build --project src -- m1
dotnet test VoxelBench.slnx -c Release --no-build -m:1 --filter FullyQualifiedName~SpatialGridTests
```

Alle Achsen und Layer teilen den Ursprung (0, 0, 0). Ein feiner Schritt
entspricht hier 0,5 m. Ein Chunk der Tabelle ist 16 Schritte breit (8 m).
Die linke Grenze gehört zur Zelle, die rechte zur nächsten. So liegt
−0,01 m im letzten Feld von Chunk −1, während 0 m das erste Feld von
Chunk 0 trifft. Bei −8 m beginnt Chunk −1 genau mit Feld 0.

| x (m) | Feinindex | Chunk | Lokal (0,5 m) | Zellursprung (2 m) in m |
| ---: | ---: | ---: | ---: | ---: |
| -8.01 | -17 | -2 | 15 | -10 |
| -8.00 | -16 | -1 | 0 | -8 |
| -7.99 | -16 | -1 | 0 | -8 |
| -0.50 | -1 | -1 | 15 | -2 |
| -0.01 | -1 | -1 | 15 | -2 |
| 0.00 | 0 | 0 | 0 | 0 |
| 0.49 | 0 | 0 | 0 | 0 |
| 0.50 | 1 | 0 | 1 | 0 |
| 1.99 | 3 | 0 | 3 | 0 |
| 2.00 | 4 | 0 | 4 | 2 |
| 7.99 | 15 | 0 | 15 | 6 |
| 8.00 | 16 | 1 | 0 | 8 |
| 8.01 | 16 | 1 | 0 | 8 |
| -4611686018427387904.00 | -9223372036854775808 | -576460752303423488 | 0 | -4611686018427387904 |
| 4611686018427387903.50 | 9223372036854775807 | 576460752303423487 | 15 | 4611686018427387902 |

Die letzte Spalte verwendet vier Schritte pro Zelle. Die Rückrichtung liefert
immer die kleinste Ecke der Zelle. Alle 64 feinen Adressen einer 2-m-Zelle
haben daher denselben Rückgabewert. Beispiel für die drei Achsen in Metern
mit Layer 2 und 8 m Chunkbreite je Achse

- (−0,01 | 0,50 | 8) ergibt den Feinindex (−1 | 1 | 16).
- Im Chunk (−1 | 0 | 1) liegt die lokale 2-m-Zelle (3 | 0 | 0).
- Ihr Ursprung (−2 | 0 | 8) m ergibt beim erneuten Adressieren auf
  Layer 2 dieselbe Adresse. Die Position innerhalb der Zelle geht verloren.

### Vertrag der Laborreferenz

`WorldPosition.ToFine()` rundet je Achse auf den nächstkleineren oder
gleichen halben Meter ab. `SpatialGrid.Locate` zerlegt den Feinindex
`f = q × C + r` mit Chunkindex `q`, Chunkbreite `C` in feinen Schritten und
`0 ≤ r < C`. Bei negativem Rest sinkt der Quotient um eins und der Rest
steigt um C. Für Schrittweite `s` ist der lokale Index `floor(r/s)`.
`CellAddress.Origin` gibt `q × C + lokal × s` als Feinindex zurück,
`WorldOrigin` die entsprechende Position in Metern.

Raster, Layer, Chunkindex und lokale Zelle bilden gemeinsam den Schlüssel.
Wie bei VoxelNexus `MasterChunk` am B01-Stand ist 0 die Basis und jede
positive Layer-ID eine getrennte Ebene. Eine Platzierung gilt ab ihrem
Offset bis ausschließlich Offset plus Größe. Ihre Priorität und die Kanäle
von `Resolve` sind von der Adresse unabhängig. M1 übernimmt die Aufteilung
von X und Z aus `LandscapeGridChunk` auch für Y, das dort begrenzt ist.

Die Achslängen sind positive Vielfache von 1, 2, 4 oder 8 feinen Schritten
je nach gewählter Zellbreite (0,5 / 1 / 2 / 4 m). Ungültige Raster, negative
Layer und lokale Indizes außerhalb des Chunks lösen Argumentfehler aus.
Weltpositionen verwenden `decimal` im Bereich [−2⁶², 2⁶²) m je Achse.
Feinindizes sind vorzeichenbehaftete 64-Bit-Werte. Bei Bereichsüberschreitung
meldet die Referenz eine `OverflowException`. M1 adressiert jeweils ein Raster.
Die Maße gelten für dieses Experiment und legen keine Spielwelt fest.

## M2 · Ein Wert pro Voxel bei gemischten Größen

Der Laborbefehl `m2` zeigt, was beim Schreiben über verschiedene
Basisadressen passiert. Nach dem Release-Build im Repository-Stamm ausführen.

```bash
dotnet run -c Release --no-build --project src -- m2
dotnet test VoxelBench.slnx -c Release --no-build -m:1 --filter FullyQualifiedName~VoxelStoreTests
```

Jede Zeile verwendet ein eigenes Raster im selben Speicher. Die drei
Materialspalten zählen, wie viele Basisadressen des Zielvoxels vor der
Änderung Erde, nach dem ersten Schreiben Stein und nach dem zweiten Sand
liefern. Die letzte Spalte zeigt den Nachbarn jenseits der Chunkgrenze
nach jedem Schreibzugriff.

| Kante (m) | Basisadressen | Schlüssel | Erde | Stein | Sand | Nachbar nach Stein / Sand |
| ---: | ---: | ---: | ---: | ---: | ---: | :--- |
| 0.5 | 1 | 1 | 1 | 1 | 1 | Erde / Erde |
| 1.0 | 8 | 1 | 8 | 8 | 8 | Erde / Erde |
| 2.0 | 64 | 1 | 64 | 64 | 64 | Erde / Erde |
| 4.0 | 512 | 1 | 512 | 512 | 512 | Erde / Erde |

Der Chunk (−1, 0, 0) misst 8 × 12 × 4 m, also 16 × 24 × 8 Basisschritte.
Bei 2 m Kantenlänge enthält er 4 × 6 × 2 Voxel. Seine letzte Zelle
(3, 5, 1) umfasst die Basisindizes −4 bis −1, 20 bis 23 und 4 bis 7.
Ein Schreibzugriff bei (−1, 23, 7) setzt alle 64 Positionen auf Stein.
Der zweite bei (−4, 20, 4) ersetzt den gesamten Wert durch Sand.
(0, 23, 7) gehört schon zum nächsten Chunk. Bei 0,5 m gibt es nur eine
Adresse für beide Schreibzugriffe.

### Speichervertrag im Labor

- `SpatialGrid` nimmt die physische Ausdehnung in Basisschritten und den
  Faktor 1, 2, 4 oder 8 entgegen. Für feste Voxelzahlen multipliziert
  `SpatialGrid.FromCellCounts` jede Achsenanzahl mit dem Faktor. So können
  acht Voxel je nach Raster 4, 8, 16 oder 32 m abdecken.
- `VoxelStore<T>.AddChunk` registriert ein Raster und eine Ebene an einem
  durch die jeweilige Chunkbreite teilbaren Ursprung. Doppelte, verschobene
  oder über den Indexbereich hinausragende Chunks scheitern vor dem Eintrag.
  Das Raster wird beim Zugriff explizit gewählt. Es gibt keine automatische
  Priorität zwischen Rastern.
- `store[grid.Locate(position, layer)]` verwendet den M1-Schlüssel.
  Pro beschriebener lokaler Zelle wird ein vollständiger Wert gespeichert.
  Unbeschriebene Zellen eines registrierten Chunks liefern `default(T)`
  (im Beispiel Erde). Bei fehlendem Chunk melden Lesen und Schreiben
  `KeyNotFoundException`. Kein Zugriff erzeugt einen Chunk.
- Ein Voxel ist die kleinste separat beschreibbare Einheit seines Rasters.
  Es entstehen keine Teilwerte, Überlagerungen oder automatischen Verfeinerungen.
  Räumliche Atomarität gibt keine Garantie für parallele Zugriffe.
  Die Tabelle prüft die Zuordnung und erlaubt keine Leistungsbewertung.

## M3 · Typisierte Voxel im selben Speicher

Der Laborbefehl `m3` schreibt fünf Chunks mit je 32³ Zellen auf getrennten
Ebenen in ein Speicherabbild und lädt es neu. Alle Ebenen verwenden dasselbe
2-m-Raster. Nach dem Release-Build im Repository-Stamm ausführen.

```bash
dotnet run -c Release --no-build --project src -- m3
dotnet test VoxelBench.slnx -c Release --no-build -m:1 --filter FullyQualifiedName~TypedVoxelStoreTests
```

Der Schreibzugriff bei Basisindex (3, 3, 3) trifft den ersten Voxel jeder
Ebene. Nach dem Laden müssen alle 64 Basisadressen je Ebene denselben
vollständigen Wert liefern. Die Zelle bei (4, 0, 0) bleibt leer. Die CLI
vergleicht auch die Bytes nach erneutem Speichern und prüft die Gesamtlänge.

| Schema v1 | Nutzdaten (B) | Abstand (B/Zelle) | Füllbytes/Zelle | Kopf (B) | Treffer nach Laden |
| :--- | ---: | ---: | ---: | ---: | ---: |
| Terrain | 32768 | 1 | 0 | 60 | 64 |
| Building | 65536 | 2 | 0 | 61 | 64 |
| Farm8 | 98304 | 3 | 0 | 62 | 64 |
| Mask | 32768 | 1 | 0 | 60 | 64 |
| Farm16 | 131072 | 4 | 0 | 63 | 64 |

```text
M3 OK · 360448 B Nutzdaten + 314 B Metadaten = 360762 B
Feuchte nach Laden · Farm8 255 · Farm16 256
```

### Adresse, Typ und Leerwert

`TypedVoxelStore.AddChunk` registriert pro Raster, Ebene und Chunk genau
ein Schema. `Read<T>` und `Write<T>` verwenden die vollständige Adresse aus
`SpatialGrid.Locate` wie in M2. Für feinere Änderungen ist ein eigenes
feineres Raster erforderlich. Bei fehlendem Chunk folgt eine
`KeyNotFoundException`, bei unpassendem Typ eine `InvalidOperationException`
vor jeder Änderung. Auch gleich breite Typen sind nicht austauschbar.

| ID | Name | Felder in Speicherreihenfolge | Leerwert |
| ---: | :--- | :--- | :--- |
| 1 | Terrain | Material (Byte) | 0 |
| 2 | Building | Gebäude (UInt16) | 0 |
| 3 | Farm8 | Bodentyp, Status, Feuchte (je Byte) | (0, 0, 0) |
| 4 | Mask | bool als Byte 0 oder 1 | false |
| 5 | Farm16 | Bodentyp und Status (je Byte), Feuchte (UInt16) | (0, 0, 0) |

Feuchte ist ein synthetischer Rohwert. 256 bleibt mit Farm16 erhalten.
Eine Umwandlung zwischen den beiden Schemata findet nicht statt.

### Kosten und Grenzen der Laborreferenz

- Die dichten Arrays enthalten einen Wert pro Voxel. Der Abstand im Array
  kommt aus `Unsafe.SizeOf<T>()`. Die Differenz zur Summe der Feldbreiten
  sind Füllbytes. Die Maske verwendet ein volles Byte pro Zelle.
- Das Laborabbild beginnt mit `VBM3` und der Chunkanzahl (zusammen 8 B).
  Die Reihenfolge folgt Ebene, Schritt, Ausdehnung und Chunkindex, je
  Tripel X/Y/Z. Jeder Chunk speichert Ausdehnung und Ursprung in
  Basisschritten (6 × 8 B), Ebene (4 B), Schritt, Typkennung und Version
  (je 1 B), Nutzdatenlänge (4 B) und den codierten Leerwert (1–4 B).
  Danach folgen die Felder ohne Füllbytes, X läuft am schnellsten.
  Mehrbytewerte verwenden Little Endian. Laden erzeugt einen neuen Speicher.
- Die Metadatenzahl gilt nur für das Abbild. Index, Objektköpfe, temporäre
  Kopien und Heap-Verbrauch sind darin nicht enthalten. Die Strukturprüfung
  erkennt keine beliebigen Änderungen an gültigen Werten. Das Format dient
  ausschließlich dem Laborvergleich mit vertrauenswürdigen Daten im Speicher.
  Es gibt keine Migration, Leistungswertung oder Änderung an B01.

## M4 · Gelände, Fundament und Tunnel

Ein 2-m-Geländevoxel und 4 × 4 × 4 feine Baupositionen decken denselben
Raum ab. Der Laborbefehl zeigt, welche Schicht an jeder 0,5-m-Position
sichtbar ist. Nach dem Release-Build im Repository-Stamm ausführen.

```bash
dotnet run -c Release --no-build --project src -- m4
dotnet test VoxelBench.slnx -c Release --no-build -m:1 --filter FullyQualifiedName~VoxelOverlayTests
```

Die ersten drei Zahlenspalten zählen Positionen, die letzte nennt die
Materialkennung im Gelände. Das Fundament liegt bei y = 1 und x,z jeweils
in {1, 2}. Der Tunnel verläuft bei y = z = 1 von x = 0 bis 3. Er trifft
zwei Bauteile. Nur für die vierte Zeile steigt der Rang des Baus auf 30.
Beide Schichten behalten dabei ihre ursprünglichen Werte.

| Schritt | Gelände | Bau | Ausgehöhlt | Grundmaterial |
| :--- | ---: | ---: | ---: | ---: |
| Gelände | 64 | 0 | 0 | 7 |
| Fundament | 60 | 4 | 0 | 7 |
| Tunnel | 58 | 2 | 4 | 7 |
| Bau hat Vorrang | 58 | 4 | 2 | 7 |
| Tunnel entfernt | 60 | 4 | 0 | 7 |
| Grundwert geändert | 60 | 4 | 0 | 8 |
| Fundament entfernt | 64 | 0 | 0 | 8 |

```text
M4 OK · 7 Schritte · je 64 Ziel- und 64 Nachbaradressen
```

Ein Schreibzugriff bei (1, 1, 1) ersetzt das gesamte Gelände unter dem
Fundament durch Material 8. Nach dem Rückbau erscheint dort ebenfalls 8.
Der Nachbar bei x = 4 bis 7 behält Material 9. Ein unabhängiges feines Feld
gibt die erwartete Herkunft, das Material und die Maske für alle 128
Positionen je Schritt vor. Die Tests prüfen zusätzlich einzelne Eingriffe
auf beiden Seiten der Nullgrenze und die unveränderten Rohdaten.

### Beispielregel im Labor

`VoxelOverlay` registriert pro Region getrennte M3-Chunks. Nur die
Leseansicht kombiniert sie. Die Parameter von `OverlayRules` bestimmen
die Zuordnung und den Vorrang, wie in `src/M4Table.cs` gezeigt.

- `TerrainRank` 0 liefert das Grundmaterial (Byte). 0 ist leer.
  `BuildingRank` 10 ersetzt es bei einer Bauteilkennung ungleich 0.
  Die Tabelle `Materials` ordnet hier der UInt16-Kennung 513 das Material
  23 zu. Eine fehlende Zuordnung oder Material 0 ist ein Fehler.
- Eine aktive Schnittmaske mit `CutEnabled` und `CutRank` 20 höhlt
  ausdrücklich aus. Der höchste beteiligte Rang bestimmt Belegung und
  Material zusammen. `Empty` und `Excavated` sind beide frei, aber nur
  der zweite Zustand verdeckt darunterliegende Beiträge. Bauteil 0 und
  Schnittwert false entfernen den jeweiligen Beitrag.
- Eine zweite, unabhängige Maske kombiniert `BaseMaskRank` 0 und
  `FineMaskRank` 10. Zwei feine boolesche Ebenen speichern Anwesenheit
  und Wert. So kann false ein true verdecken. `SetFineMask(p, null)`
  lässt den Grundwert wieder durch. Diese Maske ändert die Belegung nie.
- Bei gleichem höchstem Rang im selben Kanal meldet die Abfrage Position,
  Beiträge und Rang als Konflikt. Die Schreibreihenfolge entscheidet nichts.
  `ReadLayers` gibt die getrennten Beiträge auch im Konfliktfall zurück.
  Landwirtschaft bleibt über `ReadFarm` separat lesbar.
- Fehlende Regionen lösen wie in M3 eine `KeyNotFoundException` aus.
  Die dichten Testdaten erlauben keine Aussage zu Speicherbedarf oder
  Geschwindigkeit in Spielen. Es gibt keine automatische Verfeinerung.

## M5 · Nachbarn an einer Chunkgrenze

Nach dem Release-Build im Repository-Stamm ausführen. Für die Wiederholung
den Pfad aus der letzten Ausgabezeile einsetzen.

```bash
dotnet run -c Release --no-build --project src -- m5
dotnet run -c Release --no-build --project src -- m5 verify /pfad/zur/seam.json
dotnet test VoxelBench.slnx -c Release --no-build -m:1 --filter FullyQualifiedName~VoxelFacesTests
```

Der Blick geht in Richtung +X. An der Grenze x = −4 m trifft ein 2-m-Voxel
mit Material 7 auf 16 Bauteile mit Kennung 513. Die Naht reicht bei Y und Z
jeweils von −2 m bis 0 m. Die Schnittmaske bei (−4, −1,5, −1,5) m hat in
M4 Vorrang vor dem Bauteil. Sie legt ein Quadrat von 0,25 m² frei. Nach der
Rücknahme verdeckt das Bauteil dieses Quadrat wieder. Der Versuch simuliert
das Entladen des Nachbarchunks über die Leseansicht. Die Daten bleiben erhalten.

| Schritt | verdeckt m² | frei m² | unbekannt m² |
| :--- | ---: | ---: | ---: |
| Ausgang | 4.00 | 0.00 | 0.00 |
| Aushöhlung | 3.75 | 0.25 | 0.00 |
| Rücknahme | 4.00 | 0.00 | 0.00 |
| Entladen | 0.00 | 0.00 | 4.00 |
| Wiederladen | 4.00 | 0.00 | 0.00 |

Beide Aufrufe melden `M5 OK · 5 Schritte · je 16 Teilflächen`. Pro Lauf
entstehen unter `artifacts/m5/<ID>/` ein Bericht mit UTC, Buildversion und
SHA-256 sowie die Datei `seam.json`. Das feste Profil `m5-smoke-v1` enthält
Rasterdaten in 0,5-m-Einheiten, Schichtregeln, Änderungen, Sollwerte und
Kontakte in aufsteigender Z- und darin Y-Reihenfolge. Die Abfrageraster haben
4 m Chunkkante. M4 liefert die Belegung aus seinen 2-m-Regionen. `verify`
berechnet den festen Fall neu und vergleicht den Export bytegenau. Auch eine
Umformatierung führt zu Exitcode 1. Der Versuch bewertet keine Leistung.

### Flächen und Änderungen

- `VoxelFaces.Query` verwendet eine M1-Quelladresse, eine der sechs Richtungen,
  Zielraster und Zielschicht sowie eine Leseansicht. Ausgerichtete Seiten
  zerfallen in Quadrate mit der kleineren Voxelbreite. Pro Nachbar gibt es
  einen Eintrag, auch über mehrere Chunks. Sein Anteil bezieht sich auf die
  Quellseite. Das gleiche Quadrat belegt hier 1/16 der groben und 1/1 der
  feinen Seite. Überlappende Volumen werden abgewiesen. Kanten und Ecken
  haben keine Fläche und sind eigene Kontaktarten.
- Jedes 0,5-m-Quadrat kennt beide M4-Werte. Zwei belegte Zellen verdecken
  einander, bei einseitiger Belegung liegt deren Fläche frei. Zwei leere
  Zellen erzeugen keine Oberfläche. Ein fehlender Wert ergibt „unbekannt“.
  Die zusätzliche M4-Maske ändert die Belegung nicht.
- Bei festem Raster aktualisiert `Refresh` die Quadrate, deren innere oder
  äußere Adresse im geänderten Voxel bzw. Chunk liegt. So erfasst die
  Aktualisierung auch die Gegenfläche im Nachbarchunk. Grobe Schreibzugriffe
  betreffen den ganzen Voxel. Nach einem Rasterwechsel die Geometrie neu
  abfragen, nach einer globalen Regeländerung alle betroffenen Werte neu lesen.
- Die Tests vergleichen alle 16 geordneten Größenpaare aus 0,5 / 1 / 2 / 4 m
  in sechs Richtungen mit einem unabhängig aufgespannten feinen Raster.
  Sie prüfen auch negative Koordinaten, Lücken, Doppelzählung, die Rückrichtung
  und lokale Änderungen gegen eine vollständige Neuberechnung.

## M7 · Gelände, Haus und Feld

Im Repository nach dem Release-Build auf freiem Mac seriell starten. Spiele
gehen vor. Der erste Befehl ist der Standard-Smoke, der zweite die optionale
begrenzte Matrix. Die letzte Ausgabezeile zeigt die jeweilige `report.txt`.

```bash
dotnet run -c Release --no-build --project src -- m7
dotnet run -c Release --no-build --project src -- m7 matrix
python3 -B tests/verify-m7.py artifacts/m7/<Lauf-ID>
```

Der Python-Prüfer (ab 3.11) braucht nur die drei Dateien eines Laufs.
Er rekonstruiert die Zustände aus dem Szenario, vergleicht alle Prüfsummen
und kontrolliert die Dateigrößen. Nur eigene Archive verwenden. Die Rohwerte
unter `artifacts/m7/<Lauf-ID>/raw.json` enthalten Zeitstempel, Umgebung,
Build, Hashes, Last pro Start, Heapstufen, Ticks, Frequenz in Hz, Anzahl und
allokierte Bytes auf dem Messthread. Für Vergleiche die Szenario-Prüfsumme,
das Profil, die Hardware und die Variante beachten.

### Vergleich lesen

**M7 OK** setzt in jedem Schritt dieselben Werte einschließlich verdeckter
Schichten voraus. Die Tür bei x = 63/64 bleibt nach Reparatur und Laden
offen. Entfernen der Aushöhlung legt den Fels wieder frei. Eine transparente
Lücke zeigt ihn sofort. An der Tür prüft M5 zwei volle 2-m-Seiten mit je
16 verschiedenen Teilflächen und den Werten auf beiden Seiten. Fehler
brechen den Lauf vor Veröffentlichung ab. Andere Richtungen, Kanten und
Ecken decken die separaten M5-Tests ab.

Beide Welten haben 512 × 384 × 16 halbe Meter große Adressen (x, z, y).
Das Gelände besteht aus einem Sockel und einem Felsvorsprung. Fine speichert
jedes Materialbyte separat, Grid2m wie M6 ein Byte pro 4³-Gruppe. Die
horizontalen Blöcke haben 16, 32 oder 64 feine Adressen pro Kante, die Höhe
ist auf die Welt begrenzt. Keine automatische Verfeinerung. Beide Varianten
verwenden dieselben VA2-Speicher für das Feld (Active) und ein Haus in
Phase 6 (Field) sowie eine separate Aushöhlung je Hauszelle. Die
landwirtschaftlichen Werte bleiben unabhängig von der sichtbaren Oberfläche.

Bei Block48 liegen die ersten 48 Bodenwerte in einem Block, bei Spread48 in
48 Blöcken. Gießen kann weitere Blöcke anlegen. Vergleiche bei gleicher
Verteilung und Kante zuerst die gehaltenen Bytes der Welt einschließlich
Index und die Länge der vollständigen Datei nach der Reparatur. Die
Nutzdaten enthalten die reservierten Zellpuffer ohne Index oder Objektköpfe.
Diese drei Zahlen nicht addieren. Die M6-Heapkontrolle misst bei 0, 2, 4
und wieder 0 lebenden Welten. Bei instabiler Schätzung oder über 5 %
Spannweite über die Starts entfällt die RAM-Wertung. Die RAM-Angabe gilt
für die Welt vor Laden, ohne Referenz, Eingabespuren und Dateipuffer.

Für die Zugriffsfrage die Zeiten vor dem Gießen und nach dem Laden für je
1.024 sequenzielle, zufällige und grenzüberschreitende Abfragen vergleichen.
Jede liest Gelände, sichtbare Oberfläche und Bodenwert der Spalte. Eine
Änderungszeit umfasst die jeweilige vollständige Aktion. Laden umfasst die
Prüfung und Rekonstruktion aus Bytes im RAM ohne Datenträgerzugriff.
Erzeugung, Speichern und Referenzprüfungen liegen außerhalb der Zeitmessung.

Smoke nutzt Kante 64, einen Prozess und eine gemessene Folge pro Fall.
Die Matrix nutzt fünf serielle Prozesse mit wechselnder Reihenfolge, je
drei frische Folgen pro Fall. Beide wärmen jeden Fall einmal auf. Je
Operation stehen Median und Stichprobenstandardabweichung über die 15
Messwerte der Matrix, beim RAM über fünf Starts. Einzelaktionen sind kurz
und können stark streuen. Keine Hochrechnung auf Spielgeschwindigkeit oder
Freigabe einer Speicherform. Diese synthetische Welt ist besonders gut
grob darstellbar. Zusätzliche Feinschichten würden den Vorteil verringern.

### M7-Daten für B und A

`scenarios.json` enthält beide Fälle ohne Bindung an eine Chunkgröße.
Für `m7-v1` sind die Adressen nullbasiert, x läuft zuerst, dann z und y.
Ursprung und Größenvektoren stehen in x,y,z. TerrainBytes ist Base64 mit
128 × 96 × 4 Bytes, je Wert auf 4 × 4 × 4 Basisadressen wiederholen.
Der Boden beginnt mit Nullen und den Einträgen in Ground. Das Haus hat
16 × 12 × 11 Werte in x,z,y am Ursprung (56,4,58) wie bei VA2. Reads
liefert die konkreten Adressen unabhängig vom Zufallsgenerator.
Die Reihenfolge gibt Steps vor. Water schreibt auf das Feld, die übrigen
Schreiblisten adressieren das Haus. Opening setzt die Aushöhlung zusätzlich
zum Nullwert, Remove löscht sie. Load überträgt alle Schichten unverändert.

Expected enthält SHA-256 nach jedem Schritt. Terrain und Farm verwenden
expandierte Bytes, Building vorzeichenlose 16-Bit-Werte in Little Endian,
Cut ein Byte pro Hauszelle. Visible enthält erst die Materialbytes der
gesamten Welt und danach die Herkunft je Hauszelle (0 leer, 1 Gelände,
2 Bau, 3 ausgehöhlt). Aushöhlung hat Vorrang vor Bau, Bau vor Gelände.
Baumaterial ist 16 plus das niederwertige Byte des Bauteils. Der unabhängige
Python-Prüfer zeigt die vollständige Dekodierung. B01 bleibt separat.

## M6 · Gleiche Welt, andere Speicherform

Auf einem freien Mac nach dem Release-Build im Repository-Stamm ausführen.
Die beiden Befehle laufen nacheinander. Der erste startet ausschließlich
einen Smoke-Lauf. Der zweite erstellt den lokalen P6-Bericht ohne Messung.

```bash
dotnet run -c Release --no-build --project src -- m6
dotnet run -c Release --no-build --project src -- report artifacts artifacts/m6.html
```

Der erste Aufruf meldet bei Erfolg **M6 OK · 8 Varianten** und den Pfad zur
`report.txt`. Unter `artifacts/m6/<Import-ID>/` liegen zudem die Rohwerte
`raw.json`, der M5-Nachweis `seam.json` und die P6-Zusammenfassung
`summary.json`. Zum Übertragen den vollständigen Ordner unter `m6/` der
Zielarchivwurzel ablegen und diese als erstes Argument von `report` verwenden.
Unter **M6 · Smoke** im HTML-Bericht die Messgröße wechseln. Für die
Speicherfrage „Gehalten“ in B/Welt, für die Zugriffszeit „Zeit“ in ns/Auftrag
wählen. Die Spalte SD zeigt die Stichprobenstandardabweichung über fünf Starts.
Einträge mit k.A. sind unbekannt. Die Auswertung prüft Prozessfolge,
Vollständigkeit, Modelle, M5-Export und Prüfsummen gegen die feine Referenz.
Sie berechnet die Zusammenfassung aus den Rohwerten neu und weist Abweichungen
aus. Nur vertrauenswürdige Archive verwenden.

### Was gleich bleibt

Zwei Würfel mit je 4 m Kantenlänge umfassen 128 m³. Auf dem 0,5-m-Raster
sind das 16 × 8 × 8 Adressen, x von −8 bis 7, y und z von 0 bis 7.
Links beginnt das Gelände mit Material 7, rechts mit 9. Die Basismaske
ist überall falsch. Sie ist bei den Kontrollen konstant und im M4-Speicher
als eigene Schicht vorhanden. Landwirtschaft (Farm16), Gebäude (UInt16),
Aushöhlung und optionale Maske bleiben immer fein. Ein grober Wert wird
stets vollständig ersetzt. Es gibt keine impliziten Ausnahmen im Gelände.
Gezielte Ausnahmen entstehen als Beiträge der getrennten Feinschichten.
Ihre Kapazität ist bereits bei leerer Welt reserviert.

| Variante | Wozu der Vergleich dient | Terrain in B |
| --- | --- | ---: |
| Fine | Durchgehend fein, Byte, X zuerst | 1024 |
| Wide | Wie Fine mit UInt16 für dasselbe Material | 2048 |
| ZFirst | Wie Fine mit Z zuerst | 1024 |
| Grid1m / Grid2m / Grid4m | Wie Fine mit größerer Geländevoxel-Kante | 128 / 16 / 2 |
| Map2m | M1-Adresse und M2-Wörterbuch, gleiche Feinschichten wie Grid2m | 16 |
| Overlay2m | M3 und M4 mit 16 Regionen und je sieben typisierten Chunks | 16 |

Grid2m speichert 64-mal weniger Geländewerte als Fine. Der Effekt auf die
gesamte Welt hängt auch von den Feinschichten und dem Index ab. Map2m und
Overlay2m zeigen die Kosten kompletter Implementierungen. Beide verändern
mehrere Faktoren. Für einzelne Ursachen die ersten sechs Kontrollen verwenden.

### Zugriffe und Grenzen der Messung

Jede Folge umfasst 128 verschiedene Adressen. Sequential durchläuft die erste
XY-Ebene, Random mischt alle Adressen mit Seed 1150 und nimmt die ersten 128.
Boundary wechselt zwischen beiden Seiten von x = 0. Write setzt die feinen
Beiträge, Read liest alle Schichten und die sichtbare Oberfläche. Paint ersetzt
je Auftrag das Gelände des zugehörigen 4-m-Würfels, also 512 feine Werte.
Remove löscht nur die feinen Beiträge und legt den aktuellen Grundwert frei.
Face fragt bei Boundary einmal die 16 Teilflächen einer 2-m-Seite in Richtung
+X mit M5 ab. Die Bezugsgröße ist jeweils ein solcher Auftrag. Keine Zeit
für einen ganzen Würfel mit der für eine Einzeladresse gleichsetzen.

Pro Variante und Folge prüft ein Aufwärmdurchgang alle Antworten vor der
Zeitnahme. Eine unabhängige feine Erwartung kontrolliert auch verdeckte Daten,
Masken und die Zustände nach jeder Phase. Die Messung schließt den Zugriff
und bei Read die Ablage im vorbereiteten Antwortpuffer ein. Eingabeerzeugung,
Kontrollen, Hashbildung und Rücksetzen liegen außerhalb. Der SHA-256 umfasst
die geordnete Adressfolge und sämtliche Werte inklusive sichtbarer Oberfläche.
Das zusätzliche Originalbeispiel aus M5 prüft auch den fehlenden Nachbarn.

Das Profil `m6-v1` startet 5 × 8 Prozesse seriell und kehrt die Reihenfolge
in jeder zweiten Serie um. Die stufenweise JIT-Kompilierung ist für die
Messprozesse ausgeschaltet. Die Speicherprüfung übernimmt aus P5 die
64 Kontrollarrays, den Leeraufruf und die Plausibilitätsgrenze von 5 %.
Nach Speicherbereinigung werden 0, 8, 16 und wieder 0 lebende Welten
verglichen, getrennt für 0, 1 und 128 Änderungen an der Grenze. Die Differenz
von 0 zu 16 geteilt durch 16 schätzt die zusätzlich gehaltenen verwalteten
Bytes je Welt. Geteilte Daten fallen aus der Differenz heraus.
Das Indexmodell zählt reservierte Schlüssel, Verweise, Hashwerte, Verkettung
und Buckets ohne Objektköpfe und Ausrichtung. Die Prozessspitze unter macOS
kommt aus `/usr/bin/time -l`. Diese Größen nicht zum Heap addieren.

Aufbauallokationen enthalten Befüllung und Änderungen. Beim Zugriff sind alle
dauerhaften Speicherplätze vorab belegt. Adressobjekte und das verworfene
Flächenergebnis bleiben nach der Auswertung außerhalb der Welt. Daher sind
hier sämtliche im Messintervall auf dem aktuellen Thread allokierten Bytes
temporär. Die beiden Spalten überlappen vollständig. Sie geben weder die
gleichzeitige Spitze noch native Allokationen an. Die kurzen Einzelmessungen
können stark streuen und erlauben keine Leistungsfreigabe.

## Referenz B01

B01 enthält die Eingaben und Sollwerte der zwölf P3-Fälle für andere
Implementierungen. Die Prüfung misst keine Laufzeit und erzeugt keinen Punkt
im Offline-Bericht. Historische Importe bleiben unverändert und erhalten
keine nachträgliche B01-Kennung.

### Reproduzieren und prüfen

Im Repository-Stamm mit .NET SDK 10. Spiele haben Vorrang. Vor dem Start
Prozesse und Last prüfen, bei laufenden Spiele-Builds oder unklarer Last
warten. Die Befehle einzeln nacheinander ausführen.

```bash
dotnet build VoxelBench.slnx -c Release -m:1
dotnet test VoxelBench.slnx -c Release --no-build -m:1
dotnet run -c Release --no-build --project src -- b01 verify .
```

`verify` vergleicht den vollständigen Inhalt der beiden B01-Verzeichnisse
mit einer Neuberechnung einschließlich Manifest und Prüfsummen. Eine falsche
Reihenfolge fällt auch bei nachträglich angepassten Prüfsummen auf.
Bei Erfolg erscheint eine JSON-Zeile mit `Dataset` B01, `Cases` 12 und
`ManifestSha256`. Ein Datenfehler liefert Exitcode 1, falsche Argumente 2.

Für eine separate Kopie einen neuen Zielpfad wählen. Vorhandene Ziele bleiben
erhalten. `generate` legt beide Verzeichnisse an und prüft das Ergebnis.

```bash
tmp=$(mktemp -d)
dotnet run -c Release --no-build --project src -- b01 generate "$tmp/kopie"
dotnet run -c Release --no-build --project src -- b01 verify "$tmp/kopie"
```

Der unabhängige Abgleich benötigt zusätzlich Bash, Git, tar, diff, den lokalen
VoxelNexus-Klon mit dem unten genannten Commit und Zugriff auf die Paketquellen
oder einen vollständigen Cache. Nach dem Release-Build ausführen.

```bash
bash tools/check-b01.sh /pfad/zu/VoxelNexus
```

Der Helfer prüft die gelieferten Dateien, erzeugt zwei frische Kopien und
vergleicht alle Bytes miteinander und mit dem Repository. Er entpackt nur
den fixierten Commit mit `git archive`. Der separate Prüfer referenziert die
Originalsuite und vergleicht jede Zelle, alle Koordinaten und Einzelantworten
sowie die 24 Rückgaben der Originalmethoden ohne Zeitmessung. Erwartet wird
`B01 OK: 12/12 pairs`. Das zuerst ausgegebene temporäre Verzeichnis enthält
die beiden Kopien und den isolierten Build.

### Austauschformat

`reference/B01/manifest.json` ist UTF-8 ohne BOM mit LF. Die SHA-256-Datei
daneben bezieht sich auf die exakten Manifestbytes. `Files` nennt relative
Pfade ab der Wurzel, Bytezahlen und SHA-256 über die jeweiligen Rohbytes.
Alle Nutzdateien in `datasets/B01` sind ohne Kopfzeile oder Trennzeichen.
`E` steht für 8 oder 16, `P` für Sparse oder Checkerboard.

| Datei | Inhalt |
| --- | --- |
| `E.xyz.bin` | 1.024 Tripel x, y, z, je Komponente UInt32 Little Endian |
| `E-P.full.bin` | Je Zelle ein Byte 0 oder 1 in linearer Reihenfolge |
| `E-P.words.bin` | Dieselben Zellen als UInt64 Little Endian, acht Bytes je Wort |
| `E-P.answers.bin` | Je Abfrage ein Antwortbyte 0 oder 1 in Abfragereihenfolge |

Alle Achsen beginnen bei null. Bei X = Y = Z = E läuft x zuerst, dann y,
dann z. Zellindex j = x + X·(y + Y·z), Volumen V = X·Y·Z. Offset 0 auf
allen Achsen, kein Zufallsseed. Sparse belegt Zellen, wenn 31x + 17y + 13z
durch 19 teilbar ist. Checkerboard belegt Zellen mit geradem x + y + z.

Wortindex = j div 64, Bit = j mod 64 vom niederwertigsten Bit aus.
Bei V mod 64 = r > 0 sind im letzten Wort nur die unteren r Bits gültig.
Die übrigen Bits müssen null sein. Bei r = 0 sind alle 64 Bits gültig.
Die Tests mit 63, 64 und 65 Zellen gehören außerhalb der zwölf Fälle zur
Formatprüfung.

`Cases` nutzt die P6-Merkmale Edge, Pattern, Type, Seed und Operation.
`Expected` gilt für jede Variante in `Variants` (je eine P6-Zeile mit
Variant Binary oder Full). `Unit` bezeichnet die Bezugsgröße. IsSet zählt
Treffer für i = 0 bis 1023 bei j = i mod V. Bei 8³ sind das zwei vollständige
Durchgänge, bei 16³ nur z = 0 bis 3. CountSetBits und CountClearBits zählen
belegte bzw. freie Zellen des gesamten Chunks.

| E | P | IsSet | CountSetBits | CountClearBits |
| --- | --- | ---: | ---: | ---: |
| 8 | Sparse | 54 | 27 | 485 |
| 8 | Checkerboard | 512 | 256 | 256 |
| 16 | Sparse | 54 | 215 | 3881 |
| 16 | Checkerboard | 512 | 2048 | 2048 |

### Herkunft und Versionierung

`Revision` bezeichnet VoxelNexus `a65c24eccb1128dd277074d41ad013b059f2ae96`.
`BenchBase` ist der P6-Ausgangsstand. Referenzumgebung ist .NET 10 auf
Apple M5. Im unveränderten B01-Manifest bleiben die Unity-Felder leer.
Der [Unity-Selbsttest](#unity-selbsttest) erfasst diese je Lauf.
Die CLI liefert den beim Build eingebetteten VoxelBench-Commit in `BenchHead`
(ohne Git-Information null), die SHA-256 der ausgeführten DLL in
`RunnerSha256` sowie Runtime, Architektur und Betriebssystem separat zum
Manifesthash. Lokale Änderungen können vom Commit abweichen. Für Vergleiche
einen sauberen Git-Stand bauen und die Ausgabe zusammen mit SDK-Version,
Hardware und Laufkontext sichern. Ein neuer Build allein ändert B01 nicht.

Änderungen an Referenzstand, Regeln, Reihenfolge, Kodierung oder Sollwerten
erhalten eigene Verzeichnisse unter `reference/B02` und `datasets/B02` und
einen eigenen Generatorstand. B01, seine Prüfung und alle früheren Rohdaten
bleiben erhalten. Bei Vergleichen Datenversion und Manifesthash mitführen.

## Belegungsdichten A1

A1 ergänzt [B01](#referenz-b01) um 33 Kombinationen aus Kantenlänge und
Zielbelegung. Der Generator prüft zuerst alle B01-Dateien. Die Ausgabe
enthält je Fall eine boolesche Maske und eine separate Folge von
Materialwerten. Beide belegen genau dieselben Positionen.

Im Repository-Stamm nach dem Release-Build aus dem Schnellstart ausführen.
Vorher Last prüfen und laufenden Spiele-Builds Vorrang lassen.

```bash
dotnet run -c Release --no-build --project src -- a1 generate . probe
dotnet run -c Release --no-build --project src -- a1 verify . probe
# Optionaler unabhängiger Abgleich mit Python 3
python3 -B tests/verify-a1.py artifacts/adaptive/probe
```

Beide CLI-Aufrufe melden bei Erfolg `Cases` 33, `Inputs` 66, `Seed` 1092,
denselben Manifesthash und den Manifestpfad. Unter `artifacts/adaptive/probe/`
liegen die Rohbytes, die Kopie des [A1-Manifests](experiments/adaptive/manifest.json)
und `manifest.json.sha256`. Für weitere Erzeugungen einen neuen Namen aus
ASCII-Buchstaben, Ziffern, Bindestrichen oder Unterstrichen wählen.
Vorhandene Ziele bleiben erhalten. Bei fehlenden, zusätzlichen oder
abweichenden Daten endet die Prüfung mit Exitcode 1. Sie vergleicht alle
Bytes in Zellreihenfolge, auch nach einer Neuberechnung der Prüfsummen.

| Kante | Ziel | Belegt / Zellen | Tatsächlicher Anteil |
| ---: | ---: | ---: | ---: |
| 8 | 0 % | 0 / 512 | 0 % |
| 8 | 1 % | 5 / 512 | 0,9765625 % |
| 8 | 5 % | 26 / 512 | 5,078125 % |
| 16 | 50 % | 2.048 / 4.096 | 50 % |
| 32 | 99 % | 32.440 / 32.768 | 98,9990234375 % |
| 32 | 100 % | 32.768 / 32.768 | 100 % |

Je Kante gelten 0, 1, 5, 10, 25, 50, 75, 90, 95, 99 und 100 %.
`Occupied` ist die auf ganze Zellen gerundete Anzahl, bei Gleichstand
aufgerundet. `ActualPercent` ergibt sich aus 100 × Occupied / Cells.
Der 8³-Fall mit 5 % hat eine Zelle weniger als B01 Sparse. Eine einzelne
belegte Zelle ist ein eigener Test außerhalb der Prozentreihe.

Für Version 1 alle Zellindizes j ab null mit x als schnellster Achse wie in
B01 nummerieren. Für jedes j die drei UInt32-Werte 1092, Kante und j in
Little Endian hintereinander schreiben. Aufsteigend nach den 32 Bytes
des SHA-256 dieser zwölf Bytes sortieren, bei Gleichheit nach j. Die ersten
`Occupied` Positionen belegen. Bei wachsender Dichte bleiben zuvor belegte
Zellen erhalten. Die Dateien folgen der ursprünglichen Indexreihenfolge.

* `Mask` enthält je Zelle ein Byte, 0 für leer und 1 für belegt.
  Full&lt;bool&gt; und Binary erhalten dieselbe Maske.
* `Materials` enthält je Zelle einen UInt32 Little Endian. Der Wert 0
  kommt `Empty` Mal vor, Material 1 genau `Occupied` Mal. Full&lt;uint32&gt;
  und Flex&lt;uint32&gt; erhalten dieselbe Materialdatei. Vor jeder Wertung
  alle zurückgelesenen Werte positionsgenau mit der Eingabe vergleichen.

Dateinamen sind relativ zum erzeugten Verzeichnis. SHA-256 bezieht sich
jeweils auf die Originalbytes. Das Manifest enthält den B01-Manifesthash.
A1 hält die Materialart konstant und prüft reproduzierbare Eingaben.
Aus dieser Reihe allein folgt keine Leistungs- oder Umschaltschwelle.

## Räumliche Verteilung A2

Wie stark kann sich ein Würfel bei gleicher Belegung unterscheiden? Bei 8³ und
50 % enthalten alle fünf Varianten genau 256 leere und 256 belegte Zellen.
Eine kompakte Hälfte hat nur eine Trennfläche. Im Schachbrett unterscheiden
sich alle Nachbarn, die eine Fläche teilen.

| Muster | Wechsel X / Y / Z | Summe von 1.344 Paaren | Homogene Blöcke 2³ / 4³ / 8³ |
| --- | ---: | ---: | ---: |
| Compact | 64 / 0 / 0 | 64 | 64 / 8 / 0 |
| Layers | 0 / 0 / 64 | 64 | 64 / 8 / 0 |
| Scattered | 0 / 448 / 448 | 896 | 0 / 0 / 0 |
| Random | 228 / 228 / 234 | 690 | 0 / 0 / 0 |
| Checkerboard | 448 / 448 / 448 | 1.344 | 0 / 0 / 0 |

Im Projektstamm nach dem Release-Build seriell ausführen. Spiele haben
Vorrang. Für die Erzeugung zwei freie Namen wählen. Liegt eine geprüfte
A1-Ausgabe bereits vor, ihren Namen anstelle von `basis` einsetzen und
die erste Zeile überspringen.

```bash
dotnet run -c Release --no-build --project src -- a1 generate . basis
dotnet run -c Release --no-build --project src -- a2 generate . basis struktur
dotnet run -c Release --no-build --project src -- a2 verify . basis struktur
# Optionaler unabhängiger Abgleich mit Python ab 3.9
python3 -B tests/verify-a2.py artifacts/adaptive/basis artifacts/adaptive/struktur
```

Beide A2-Aufrufe melden 33 Fälle, 117 Varianten und denselben Manifesthash.
Unter `MaskChanges8At50` stehen 64 und 1344. Die separate Kontrolle
`FullControl` zeigt, warum Vollbelegung bei Materialien keine einheitlichen
Werte garantiert. Je 256 Zellen enthalten Material 1 bzw. 16777217.
In beiden Anordnungen sind alle Zellen belegt, daher bleibt `MaskChanges`
bei 0. Die exakten Werte wechseln 64 bzw. 1344 Mal. Diese Kontrolle
gehört nicht zur A1-Reihe mit nur einer Materialart.

### A2-Format und Zählweise

`artifacts/adaptive/struktur/manifest.json` bindet Version 1 über
`A1ManifestSha256` an die geprüfte A1-Ausgabe und damit an B01.
`Cases` referenziert mit `SourceId` den jeweiligen A1-Fall. Größen,
tatsächliche Zellzahlen, Indexfolge, Leerwert und Kodierung bleiben
erhalten. `Histogram` zählt alle vorkommenden Werte einschließlich
der vorhandenen Nullen. Die Maske ergibt sich aus Material ungleich 0.
`Mask` ist für Full&lt;bool&gt; und Binary, `Materials` für Full&lt;uint32&gt;
und Flex&lt;uint32&gt; bestimmt. `MaterialControl` enthält die zwei
zusätzlichen Varianten. Insgesamt entstehen 238 Nutzdateien.

* **Compact** füllt die acht Teilwürfel rekursiv in der Reihenfolge
  0 bis 7. Die Nummer ist 4x + 2y + z mit den jeweiligen Halbkoordinaten
  0 oder 1. Bei 50 % ist die Hälfte mit x kleiner als die halbe Kante belegt.
* **Layers** füllt in aufsteigender Indexfolge ganze XY-Schichten und
  gegebenenfalls einen Rest.
* **Scattered** verteilt die Zellen reihum auf die Teilwürfel
  0, 7, 3, 4, 5, 2, 6, 1. Innerhalb jedes Teilwürfels gilt dieselbe Regel.
  Bei hoher Dichte sind dadurch auch die verbleibenden Lücken verteilt.
* **Random** übernimmt die A1-Anordnung mit Seed 1092 unverändert.
* **Checkerboard** belegt die Zellen mit geradem x + y + z und setzt
  genau 50 % voraus. Sonst ist `MaskCheckerboardApplicable` falsch.
  Die Materialkontrolle nutzt die Parität nur für die zwei Materialarten.

Identische Zellfolgen eines Falls stehen einmal mit weiteren Namen unter
`Aliases`. Alle Varianten müssen die exakten Werthäufigkeiten erhalten.
`Structure` zählt innere Flächenpaare je Achse einmal, ohne Randumbruch.
`ValueChanges` ist die Summe aus Wechseln zwischen leer und belegt
(`MaskChanges`) und Wechseln zwischen verschiedenen belegten Materialien
(`MaterialChanges`). `Levels` zerlegt das Volumen ab dem Ursprung in
disjunkte Blöcke mit Kanten 2, 4, … bis zur ganzen Kante. Es zählt alle
Blöcke, leere Blöcke und homogene Blöcke nach Maske und exaktem Wert.
Leere Blöcke sind in beiden Homogenitätszahlen enthalten.

`verify` prüft B01 und A1 erneut und vergleicht sämtliche A2-Dateien
einschließlich der Zellreihenfolge und des Manifests bytegenau. Fehler
führen zu Exitcode 1. Bestehende Ziele werden nicht überschrieben.
Vor einer späteren Wertung jede Darstellung positionsgenau gegen die
passende Eingabe prüfen. Die Strukturzahlen beschreiben weder tatsächliche
Flex-Knoten noch eine Leistungs- oder Umschaltschwelle.

## Speichervergleich A3

A3 vergleicht pro A2-Anordnung die Maske in Full&lt;bool&gt; und Binary
sowie die Materialien in Full&lt;uint32&gt; und Flex&lt;uint32&gt;. Ein Faktor
unter 1 bedeutet für die gewählte Messgröße einen kleineren Wert der
Alternative. Die beiden voll belegten Materialkontrollen zählen separat.
Ein einzelner Kurzlauf erlaubt keine Aussage über Umschaltschwellen.

### Kurzlauf und Offline-Bericht

Voraussetzungen wie beim [Speicherprofil](#speicherprofil), dazu die
geprüften A1- und A2-Verzeichnisse aus [A2](#räumliche-verteilung-a2).
Im Projektstamm nach dem Release-Build auf einem freien Mac ausführen.
Vorher mit `uptime`, `top -l 1 -n 0` und der Prozessliste die Last prüfen.
Bei Konkurrenz verschieben. Spiele haben Vorrang. Den Pfad zu einem
lokalen VoxelNexus-Klon mit dem B01-Commit einsetzen.

```bash
set -euo pipefail
log=$(mktemp)
python3 -B experiments/adaptive/run-a3.py /pfad/zu/VoxelNexus basis struktur | tee "$log"
raw=$(tail -1 "$log")
cli=artifacts/bin/VoxelBench/release/VoxelBench.dll
result=$(mktemp)
dotnet "$cli" a3 "$raw" | tee "$result"
archive=$(dirname "$(tail -1 "$result")")
dotnet "$cli" report artifacts artifacts/VoxelBench.html
# Optionaler Abgleich mit den historischen Kontrollwerten auf dem B01-Mac
python3 -B tests/verify-a3.py "$archive"
```

Der Standardlauf umfasst fünf serielle Reihen mit je 16 Paaren bei 8³.
Er misst leer, alle fünf Muster bei 50 %, voll und die beiden
Materialkontrollen. Die beiden Formate wechseln je Reihe die Reihenfolge.
Jede Messung erfolgt in einem eigenen Prozess. Nur bei ausdrücklichem
Auftrag im exklusiven Zeitfenster mit `--benchmark` die 236 Paare der
ganzen Matrix messen. Identische Eingaben mit Aliasnamen zählen nur einmal.
Der Läufer entpackt die fixierten VoxelNexus-Quellen in ein temporäres
Verzeichnis. Das erste ausgegebene Verzeichnis enthält auch bei Abbruch
die vorhandenen Zwischenstände.

In der lokalen HTML-Datei **A3 · Smoke** wählen, nach **8**, **uint32**
und **50 %** filtern. Für **Compact** und **Checkerboard** die gehaltenen
Bytes vergleichen, dann die Messgröße auf den Faktor umstellen.
Bei gleicher Zellzahl kann Flex im ersten Fall kleiner und im zweiten
größer als Full sein. Bei **Materialkontrolle** sind alle Zellen belegt.
Ein Strich kennzeichnet eine Lücke, eine gemessene Null bleibt sichtbar.

### Wie die Werte entstehen

* Vorab A2 bytegenau prüfen. Jeder Prozess prüft die SHA-256 seiner
  Eingabe und liest jede Koordinate mit allen Wertbits zurück. Die
  Flex-Konvertierung verwendet ein vorhandenes Full mit derselben
  gemeinsamen Kennung wie in P5. Das Quellobjekt bleibt in der Grundlast.
* Gehaltene B/Chunk folgen der P5-Kontrolle mit 64 Puffern à 4 KiB,
  leerem Halter, N und 2N lebenden Chunks und erneut leerem Halter.
  Die Differenz nach vollständiger Speicherbereinigung berücksichtigt
  die Fragmentierung. Die P5-Grenzen von 5 % gelten auch hier.
* Nutzdaten und Metadaten sind separate Modellwerte von VoxelNexus.
  Nutzdaten umfassen Basiswerte und gesamte Wertpuffer. Metadaten umfassen
  Objektkosten, Kennungen, Feld- und Arraykosten einschließlich Struktur
  und Ausrichtung. Gemeinsam genutzte Objekte zählen pro Graph einmal.
  Diese Modellwerte nicht zu den gemessenen Heap-Differenzen addieren.
* Aufbau zählt alle auf dem Messthread zugewiesenen Bytes einschließlich
  Befüllung bzw. ToFlex. Der temporäre Anteil beim Aufbau bleibt unbekannt.
  Temporär beim Lesen erfasst einen aufgewärmten, vollständigen Durchgang
  ohne gespeicherte Ergebnisse. Der Leeraufruf muss 0 B ergeben.
  Die absolute Prozessspitze (RSS) enthält auch Start, Kontrollen und GC.
* Unter `artifacts/a3/<Import-ID>/` liegen die unveränderte `a3.jsonl`,
  `report.txt` und die P6-Tabelle `summary.json`. Der Kopf enthält Kontext,
  Last und das eingebettete A2-Manifest. Jede Messzeile nennt Eingabe,
  Reihe, Zeit, Prozess und Einzelwerte. Der Abschluss bindet die Lauf-ID.
  Nur vertrauenswürdige lokale Läufe verwenden. P6 berechnet die Tabelle
  beim Lesen erneut und prüft sie bytegenau.
* `Cases[].Metrics` enthält je Größe und Einheit beide Verteilungen und
  die fünf gepaarten Quotienten Alternative / Full. N, Median,
  Stichprobenstandardabweichung und Spannweite beziehen sich auf dieselbe
  Kennzahl. Fehlende Partner, unplausible Werte oder ein Nenner von null
  lassen die betroffene Auswertung offen. Duplikate, vermischte Profile,
  falsche Eingaben und abgebrochene Dateien werden abgewiesen.
  Ein möglicher Wechselbereich erfordert übereinstimmende unabhängige
  Benchmark-Läufe für benachbarte Istbelegungen desselben Musters bei
  gleicher Kante und Materialregel. A3 wählt kein Format automatisch.

## Wechselkosten A4

Wie viele Zugriffe muss der neue Chunk schneller beantworten, bis der
Umbau bezahlt ist? A4 vergleicht dieselben 1.024 Zugriffe auf dem
Ausgangsformat und nach einem Wechsel. Der Rückweg übernimmt auch die
gerade geschriebenen Werte. Der Kurzlauf prüft die Messkette. Er liefert
keine Wechselgrenze.

### Ausführen und nachprüfen

Wie bei [A3](#speichervergleich-a3) zuerst Last und laufende Spiele prüfen.
Nur auf einem freien Mac seriell ausführen. Nach Release-Build und
Erzeugung von A1 `basis` und A2 `struktur` im Projektstamm mit Bash starten.

```bash
set -euo pipefail
log=$(mktemp)
python3 -B experiments/adaptive/run-a3.py /pfad/zu/VoxelNexus basis struktur --conversion | tee "$log"
cli=artifacts/bin/VoxelBench/release/VoxelBench.dll
result=$(mktemp)
dotnet "$cli" a4 "$(tail -1 "$log")" | tee "$result"
archive=$(dirname "$(tail -1 "$result")")
python3 -B tests/verify-a4.py "$archive"
dotnet "$cli" report artifacts artifacts/VoxelBench.html
```

Der gemeinsame Starter prüft B01, A1 und A2, baut die Probe aus einem
temporären Archiv des fixierten VoxelNexus-Stands und prüft Materialwerte,
63/64/65 Bits und Abbruch während der Kopie. Ohne `--conversion` läuft A3.
Mit `--conversion` entstehen 16 A3-Paare bei 8³ × zwei Richtungen × drei
Folgen, jeweils in einem eigenen Prozess. Nur bei gesondertem Auftrag
im exklusiven Zeitfenster zusätzlich `--benchmark` für alle 236 Paare
verwenden. Der Python-Abgleich ist für Smoke ausgelegt.

Im Offline-Bericht **A4 · Smoke** wählen, nach **uint32** und **50 % · Mixed**
filtern. Für jedes Muster müssen FullUInt32 → Flex und Flex → FullUInt32
erscheinen. Unter Details sind je 768 Lese- und 256 Schreibzugriffe sowie
der Hinweis auf die fehlende Schwelle zu erwarten. Bei **bool** darf nur
der Wechsel zwischen FullBool und Binary erscheinen. Die Messgröße
**Hin und zurück** umfasst Belegungsprüfung, Umbau, Folge und Rückweg.
**Ohne Wechsel** umfasst ausschließlich die Folge. Die Zeitwerte lassen
sich je Richtung vergleichen. Sie belegen keinen Vorteil für ein Spiel.

### Vergleich und Grenzen

* Der Quellzustand stammt jeweils frisch aus A2. Die Eingabe wird anhand
  von SHA-256 und allen Zellen geprüft. Masken werden per Indexer kopiert.
  Materialien nutzen ToFlex und ToFull. Ein dichtes Referenzfeld liefert
  für jeden Lesezugriff die erwartete Antwort. Nach dem Wechsel, den
  Zugriffen und dem Rückweg wird jede Zelle verglichen. Ein Fehler oder
  Abbruch verhindert die Veröffentlichung des Archivs.
* Read liest, Write schreibt, Mixed schreibt ab Index 0 jeden vierten
  Zugriff. Pro Schritt gilt für den Zustand ab Seed 1095
  `s = (1664525 × s + 1013904223) mod 2³²`. Der Zellindex ist
  `floor(s × Zellzahl / 2³²)` mit x zuerst. Ab Bit 8 dienen ein Bit für
  Masken oder zwei Bits für Materialwerte, wobei 3 für 0xffffffff steht.
  Der Folgenhash umfasst pro Schritt Index, Schreibflag und Wert als
  UInt32 LE, Byte und UInt32 LE. Für Lesen ist das Wertfeld null.
* Zwei Aufwärmpaare und sechs Messpaare wechseln die Reihenfolge der beiden
  Wege. Die Belegungsprüfung zählt alle Werte ungleich null. Jeder Abschnitt
  erfasst Zeit und Allokationen des aktuellen Threads. Vorbereitete Daten,
  Ergebnisprüfung und separate Heap-Messung liegen außerhalb der Zeitfenster.
  Summen entstehen pro Messpaar vor Median und Stichprobenstandardabweichung.
* Der separate Speicherdurchlauf misst nach vollständiger GC den Zuwachs
  gegenüber leeren Haltern pro Instanz für Quelle, beide zusammen und Ziel.
  Die gemeinsame Kennung zählt beim gleichzeitigen Halten nur einmal.
  Der Rückweg beginnt mit dem nachgespielten Zielzustand. Ein Rest über
  5 % des kleineren Einzelzuwachses oder unplausible Werte ergeben eine
  Lücke. Die Momentaufnahme erfasst keine zwischenzeitlich freigegebenen
  Puffer. Deshalb gibt PeakBoundBytes für jeden Weg eine geschätzte
  Obergrenze an. Zum gemessenen Quellzuwachs kommt die größte einzelne
  Allokationssumme des Umbaus aus den sechs Paaren hinzu, als wären
  alle neuen Objekte gleichzeitig lebendig. Dies umfasst nur verwaltete
  Objekte dieses Threads. Stapel und native Puffer bleiben außen vor.
  Die absolute RSS-Spitze von `/usr/bin/time -l` umfasst beide
  Wege, Start, Kontrolle und Messreihen. Optional prüft `--budget BYTES`
  nur diese Prozessspitze. Ohne Budget oder RSS bleibt das Urteil offen.
  Es gibt keine automatische Formatwahl.
* Unter `artifacts/a4/<Import-ID>/` liegen a4.jsonl, summary.json und
  report.txt. Die Tabelle enthält Kontext, Rohhash, Folgenhash, Zeit- und
  Speicherwerte, Budgeturteil sowie OneWay und Roundtrip. Der Import
  akzeptiert nur vollständige, geordnete Läufe. Der Offline-Bericht prüft
  die Tabelle erneut. Nur eigene vertrauenswürdige Messdateien einlesen.

### Rechenbeispiel mit fiktiven Zahlen

Bei 12.000 ns für Analyse und Hinweg und einer Ersparnis von 12 − 9 = 3 ns
je Zugriff herrscht nach 4.000 Zugriffen Gleichstand. Der erste Zeitgewinn
liegt bei 4.001. Mit 9.000 ns Rückweg sind es 7.001. Allgemein gilt für
Kosten C und eine positive Ersparnis D pro Zugriff `ceil(C/D)` bis zum
Ausgleich und `floor(C/D)+1` bis zum ersten Vorteil. A4 verwendet das
Verhältnis der gepaarten Summen. Nur im Benchmark für reine Lesefolgen
mit durchgehend positiven Differenzen und höchstens 10 % Spannweite
bezogen auf den jeweiligen Mittelwert von Kosten und Ersparnis wird die
Schätzung ausgegeben. Diese Plausibilitätsregel ersetzt keine unabhängige
Wiederholung. Nach Schreibzugriffen kann sich die Struktur ändern, daher
zählt dort ausschließlich der Vergleich der tatsächlich gemessenen Folge.

## Offline-Auswahl A5

A5 simuliert eine Entscheidung vor einer Folge von Zugriffen. Das Ausgangsformat
ist vorhanden. Soll es für die erwartete Nutzungsdauer bleiben oder lohnt sich
ein einmaliger Wechsel? Für jeden Fall gibt es zwei Szenarien, einmal mit freiem
Endformat und einmal mit Rückkehr zum Ausgangsformat. Es wird kein Spiel verändert.

### Kurzlauf und Wiederholung

Wie bei A4 auf einem freien Mac nach Release-Build und Erzeugung von A1 und A2
arbeiten. Die letzte Zeile des Starters nennt die Rohdatei. Die Zahlen im Beispiel
sind frei gewählte Szenariowerte in Bytes je Chunk und in Zugriffen.

```bash
python3 -B experiments/adaptive/run-a3.py /pfad/zu/VoxelNexus basis struktur --selection
dotnet run -c Release --no-build --project src -- a5 /pfad/zu/a5.jsonl 32768 65536 1024
```

Der zweite Befehl wertet vorhandene Daten ohne neue Messung aus. Er erwartet
positive Grenzen für gehaltene Bytes und Spitzenbedarf sowie eine nichtnegative
Zahl erwarteter Zugriffe. Die letzte Zeile nennt den Textbericht. Unter
`artifacts/a5/<ID>/` liegen außerdem die unveränderte Rohdatei und
`summary.json`. Gleiche Rohdaten und Parameter liefern dieselben JSON-Bytes.
Der Kurzlauf prüft nur die Messkette. Er behält immer das Ausgangsformat und
zeigt die Vergleichszeiten ausschließlich zur Diagnose. Erst explizites
`--benchmark` am Starter erfasst die größere Matrix, nur seriell in einem
exklusiven freien Zeitfenster. Alte A4-Dateien haben keine unabhängige Prüffolge.

### Wie die Auswahl entsteht

* Grundlage sind die verifizierten A1-/A2-Daten mit Seed 1092. Compact und
  Random dienen der Kalibrierung mit Zugriffsseed 1095. Layers, Scattered
  und Checkerboard bleiben für die Prüfung mit Seed 1096 reserviert. A2
  führt gleiche Anordnungen nur einmal. Die konstanten 0- und 100-Prozent-Reihen
  entfallen, die voll belegte Materialkontrolle mit zwei Werten bleibt.
  Gemeinsame Zell- oder Folgenhashes zwischen beiden Gruppen stoppen den Import.
* Der A4-Läufer prüft alle Zellwerte und Leseantworten vor der Wertung.
  Die Analyse zählt zusätzlich zur Belegung alle ungleichen Nachbarn entlang
  der drei Achsen jeweils einmal und gleicht die Zahl mit A2 ab. Bei Materialien
  zählt die vollständige uint32-ID. Masken erlauben FullBool und Binary,
  Materialien FullUInt32 und Flex. Gleiche Kante, Belegung, Ausgangsformat
  und Zugriffsart sind Voraussetzung. Die nächste Zahl von Nachbarwechseln
  bestimmt den Kalibrierfall. Bei Mehrdeutigkeit oder fehlenden Belegen bleibt
  das Format. Diese Näherung kann strukturelle Unterschiede übersehen.
* Tatsächlich werden immer 1.024 Zugriffe nach A4 geprüft. Nur bei reinen
  Lesezugriffen skaliert die Prognose den Zugriffsanteil linear mit der
  erwarteten Anzahl. Write und Mixed erlauben keine Hochrechnung. Bei
  abweichender Länge oder erwarteter Anzahl null bleibt das Format.
* Das Budget hat Vorrang. Nur wenn das Ziel allein passt oder bei gleicher
  Zulässigkeit in allen sechs Paaren Zeit spart, kommt ein Wechsel infrage.
  Die Spannweite der positiven Einsparungen darf wie bei A4 höchstens 10 %
  ihres Mittelwerts betragen. Berechnet wird die Ersparnis gegenüber der
  unveränderten Folge ohne Analyse, abzüglich Analyse, Hinweg, Zielzugriffen
  und ggf. Rückweg. Der Entscheidungspfad zahlt die Analyse auch beim Bleiben.
  Die Offline-Auswertung selbst wird nicht als Laufzeit eines Spiels angesetzt.
* Die Schätzungen gelten für verwaltete Objekte des Messthreads. Beim Bleiben
  dient Quellgröße plus maximale Zugriffsallokation als konservative Obergrenze.
  Im Ziel zählt die größere der beiden Heap-Schätzungen vor und nach Zugriffen.
  Die Spitze berücksichtigt Analyse, Hinweg, Zugriffswachstum und ggf. Rückweg
  als getrennte Phasen. Der Prozess-RSS bleibt im Rohbeleg. Bei fehlenden
  Heap-Werten gibt es keine Empfehlung. Auch ein bestehender Budgetkonflikt
  bleibt sichtbar.
* Erst nach der Entscheidung werden beide festen Strategien für dieselbe
  Startlage verglichen. Das feste Zielformat zahlt die nötigen Umbauten.
  Beide sparen die Analyse. Zeit und Allokationen sind Mediane der Summen
  je Messpaar. Best ist das schnellste zulässige feste Format, ExtraNs die
  Differenz der Auswahl dazu. Ein Gleichstand ist kein Fehler. Die Auswertung
  trennt Fehlwechsel, verpasste Wechsel, Budgetverletzungen und Lücken. Die
  Kosten der Analyse können auch bei optimalem Format zu Mehrzeit führen.

## Dynamische Wechsel A6

Der isolierte .NET-Prototyp spielt dieselben sieben Änderungen je Startformat
und Größe durch. **Fest** behält das Format. **A5** wertet die Auswahl vor
den nächsten 1.024 Lesezugriffen mit möglichem Rückweg aus. Bei A5-Smoke
bleibt das Format erhalten. **Kontrolle** führt dieselbe Analyse aus und
fordert danach immer das Gegenformat an. Bei ausreichendem Budget zeigt
der Bericht 7/7 Wechsel je Folge, davon drei zurück zum Startformat.
0/0 bedeutet, dass es keinen Versuch gab. Die Kontrolle ist ein Funktionstest.

### Serieller Kurzlauf auf einem freien Mac

Voraussetzungen sind ein frischer Release-Build wie im Schnellstart, Python
ab 3.10, der lokale VoxelNexus-Klon mit dem B01-Commit und die Rohdatei des
A5-Kurzlaufs. Vorab Last prüfen und bei konkurrierenden Builds verschieben.
Der Starter prüft B01 und baut die Probe mit einer temporären Kopie des
fixierten Quellstands. Die erste Zeile nennt den temporären Arbeitsordner,
die letzte den Textbericht. Für spätere Vergleiche die vier Ergebnisdateien
a5.jsonl, a6.jsonl, summary.json und report.txt gemeinsam lokal aufbewahren.

```bash
python3 -B experiments/adaptive/run-a6.py /pfad/zu/VoxelNexus /pfad/zu/a5.jsonl
python3 -B tests/verify-a6.py /pfad/zum/Arbeitsordner
```

* Je 8³ und 16³ werden Schichten aufgebaut, ein Tunnel gegraben und ein
  kugelförmiger Bereich am Rand entfernt. Vier weitere Schritte verändern
  dieselben Zellen an der Wortgrenze 63/64 und am letzten Index. Masken
  bleiben bei FullBool/Binary. FullUInt32/Flex erhalten auch den Wechsel
  von 1 auf 4294967295 bei gleicher Belegung. Jeder Schritt endet mit der
  Prüfung aller Leseantworten (Seed 1097) und aller Zellen gegen ein
  separates dichtes Array. Die Rohdatei enthält Schreib- und Lesefolgen.
* Nur der serielle Besitzer darf zwischen abgeschlossenen Zugriffen
  wechseln. Die Kopie erfolgt direkt über Zellzugriffe. Nach Prüfung von
  Format, Größe, Budget, Daten, Abbruch und Version übernimmt er das Ziel
  und löst den Verweis auf die Quelle. Bei Ablehnung bleibt der letzte
  Schreibstand erhalten. Die Speicherbereinigung bestimmt den Zeitpunkt
  der tatsächlichen Freigabe. Kein Test paralleler Spielzugriffe.
* Die Beispielgrenzen `--held 524288 --peak 1048576` gelten in Bytes für
  die geschätzten Chunk-Daten nach dem Tausch bzw. für Quelle und Ziel
  zusammen. Vorab werden je dichtem oder gepacktem Ziel die Nutzdaten
  plus 512 B reserviert, bei Flex rechnerisch 512 B je möglichem Baumknoten
  bis zu den 2³-Blättern. Diese vorsichtige Schätzung kann auch einen
  passenden Wechsel ablehnen. Nach dem Kopieren zählt das VoxelNexus-Modell.
  Die Grenzen beschränken weder normale Schreibzugriffe noch Prozessspeicher.
  Bereits überschrittene Grenzen bleiben im Bericht sichtbar.
* 24 serielle Prozesse mit je einem geprüften Aufwärmdurchgang und drei
  gemessenen Wiederholungen. Gesamtzeit umfasst Aufbau, Schritte mit
  Speicherermittlung, ggf. Analyse, Kopie und Zielprüfung, Lesen und
  abschließendes Loslassen. Der zusätzliche Sollabgleich ist separat.
  Die höchste Schrittzeit stammt aus allen drei Wiederholungen.
  Thread-Allokationen enthalten auch temporäre Messobjekte. Die
  Prozessspitze (RSS) enthält zusätzlich Start, A5-Import, Aufwärmen
  und Referenzdaten. Fehlende RSS-Werte erscheinen als k.A.
  Der Kurzlauf liefert keine belastbare Leistungswertung.

## Hysterese A7

Wie oft lohnt es sich, das Speicherformat zu wechseln? A7 prüft an A6, wie
Schutzregeln auf dieselben Änderungen reagieren. Die **Modellkosten sind
frei gewählte Testwerte**. Der Kurzlauf liefert keine produktive Schwelle.

Nach dem Release-Build mit den Voraussetzungen von A6 und einer A5-Smoke-Datei
auf dem freien Mac seriell ausführen. Die erste Zeile nennt den Arbeitsordner.
Dort a5.jsonl, a7.jsonl, summary.json und report.txt gemeinsam aufbewahren.

```bash
python3 -B experiments/adaptive/run-a6.py /pfad/zu/VoxelNexus /pfad/zu/a5.jsonl --a7
python3 -B tests/verify-a7.py /pfad/zum/Arbeitsordner
```

Jeder Block im Textbericht beginnt mit Größe, Datentyp, Startformat und
Last. Für beide Größen und beide Startformate jeder Klasse gibt es fünf
Folgen mit je neun Schritten. Bei **Pendel** und **Grenze** wechseln in den
ersten acht Zellen 3/5 bzw. 2/6 Markierungen. **Stabil** hat dort keine,
**Vielfalt** acht mit Schachbrett im Rest. **Sprung** wechselt nach zwei
Schritten von Stabil zu Vielfalt und nach vier weiteren zurück. Zusätzlich
ändert sich die letzte Zelle. Masken verwenden 0/1, Materialien 1 und
4294967295 sowie 1/2 am Ende. Die Materialbelegung bleibt konstant.
Nach jedem Schritt werden alle Zellen und 1.024 Leseantworten (Seed 1098)
gegen eine getrennte Referenz geprüft. Alle Varianten eines Blocks verwenden
dieselben Eingaben. Der Prüfhelfer gleicht die Folgen über beide Startformate ab.

**Fest** hält das Format. **A5** behält es bei fehlender Evidenz ebenfalls bei.
Für die acht Kontrollen ersetzt nur die Modellentscheidung die A5-Auswahl.
A6 prüft weiterhin Ziel, Version und Budgets. Bei abgewiesenem Wechsel oder
Budgetverletzung gibt es keine A7-Wertung. Standardgrenzen wie bei A6.
Das Modell berechnet pro Schritt 100 Einheiten für Binary oder Flex und
100 + 10 × (4 − Markierungen) für Full. Die Prognose zieht für die Analyse
eine Einheit und für Hin- und möglichen Rückweg je zwei ab. Die Regeln gelten
nur für diese Modellwerte. Bei Gleichstand bleibt die Darstellung erhalten.

* **Sofort** wechselt bei positivem Nettovorteil.
* **S** verlangt mehr als 10 % der bisherigen Zugriffskosten aus Full und
  mehr als 18 % zurück. **N** verlangt mehr als 12 Einheiten Nettovorteil.
* **D** erlaubt den ersten Wechsel sofort, danach frühestens drei Schritte
  nach dem letzten erfolgreichen Wechsel. Kombinationen fordern alle Regeln.

Beispiel für 16³ uint32 ab FullUInt32 bei Sprung. Sofort wechselt in Schritt
1, 3 und 7. SDN wechselt in 1, 4 und 7. Der um einen Schritt verspätete
Rückwechsel kostet im Modell 40 zusätzliche Einheiten. Die Spalte „offen“
zählt Schritte mit positivem Modellvorteil ohne Wechsel. Der Verlust vergleicht
die ganze Folge nachträglich mit dem günstigsten Modellpfad ab demselben
Start. Nur tatsächlich ausgeführte Wechsel kosten jeweils zwei Einheiten.
Adaptive Pfade zahlen pro Schritt eine Analyse, Fest keine. Die Auswertung
behält je Endformat die bisher kleinste Summe. Die unabhängige Prüfung
rechnet alle 512 Pfade durch. Die Auswahl sieht keine künftigen Schritte.

40 serielle Prozesse, je Block ein Prozess mit zehn Varianten in fester
Reihenfolge. Pro Variante ein Aufwärmlauf und drei Messungen. Prozess-CPU
(macOS) und verstrichene Zeit umfassen Aufbau, Änderungen, Lesen der acht
Markierungen, ggf. Analyse und Wechsel einschließlich Zielprüfung, Zugriffe,
Speicherabfrage und Freigabe. Der zusätzliche Sollabgleich bleibt separat.
Der CPU-Abstand bezieht sich auf den kleinsten beobachteten Median im Block.
summary.json enthält auch die vorzeichenbehafteten Abstände zu Fest und
Sofort, Allokationen und gehaltene Bytes. Die höchste Schrittdauer ist eine
Zeitspitze, die Chunk-Spitze schätzt Bytes einschließlich paralleler Quelle
und Ziel. RSS gilt für den gemeinsamen Prozess. Reihenfolge, Messaufwand
und Streuung begrenzen die Aussage. Das Modell bildet weder reale Kosten
noch eine garantierte Einsparung ab.

## TGB-Profil VA2

VA2 untersucht synthetische Zustände bei 50 cm pro TGB-Zelle. Es lädt keine
Spielstände und trifft keine Formatentscheidung. Auf einem freien Mac mit .NET 10
und Python ab 3.11 im Repository-Stamm ausführen. Spiele-Builds gehen vor.

```bash
dotnet build VoxelBench.slnx -c Release -m:1
dotnet test VoxelBench.slnx -c Release --no-build -m:1
python3 -B experiments/va2/run.py smoke
python3 -B experiments/va2/run.py matrix
# Für das jeweils ausgegebene Verzeichnis
python3 -B tests/verify-va2.py artifacts/va2/<ID>
```

Für eine getrennte Wiederholung aller Kanten und Formate einer Welt kann man
ihren Namen angeben, etwa `python3 -B experiments/va2/run.py matrix Random-99`.
Diese Daten bleiben in einem eigenen Archiv, ohne die erste Reihe zu ersetzen.

Der kurze Lauf prüft 33 Kombinationen je Serie, die Matrix 528. Der Runner
startet je Block zwölf getrennte Prozesse mit rotierender Variantenreihenfolge
und deaktivierter Tiered Compilation. Jede Datei `1.jsonl` bis `12.jsonl` (bei Wiederholung bis `24.jsonl`) enthält
Kopf, Fälle und Abschluss. Für einen einzelnen Diagnoselauf genügt
`dotnet run -c Release --no-build --project src -- va2 smoke 1`.
`context.json` bindet die Dateien per SHA-256 an Versionen, Rechner, Last vor und
nach jeder Serie und Prozessspitzen aus dem macOS-Werkzeug time. Die Lastwerte
sind Mittel über 1, 5 und 15 Minuten, keine garantierte Exklusivität.

`report.txt` nennt die sparsamsten Kandidaten für RAM und Dateigröße je Muster,
Istbelegung und Kante. Beispiel zum Prüfen der Ausgabe bei Kante 64 und Active
in `summary.json` – Block48 muss 1 Block und 4.144 B ergeben, Spread48 bei gleich
vielen Änderungen 48 Blöcke und 196.844 B. Die 44 B Grundkosten enthalten Kennung,
Profil, Anzahl und Prüfsumme, jeder Block hat zusätzlich einen Schlüssel von 4 B.
Mit `python3 -B experiments/va2/summary.py artifacts/va2/<ID>` lassen sich beide
Ausgaben aus den unveränderten Rohdaten neu erstellen. Nur eigene Archive verwenden.

### Was gleich bleibt

* Welt und Eingabefolge entstehen vor der Aufteilung in Kanten von 16, 32 oder
  64 Zellen. Die Ziele von A1 und der Mustervergleich aus A2 gelten für die
  gesamte Fläche von 512 × 384. Compact füllt in Zeilen, Scattered verteilt mit
  teilerfremder Schrittweite, Random mischt mit Seed 1092. Geänderte Werte
  laufen je Muster zyklisch durch 1 bis 255. Der unabhängige Python-Prüfer
  vergleicht Eingaben, Aktionsfolgen, Häufigkeiten und Zeitstatistiken.
* Packed speichert Feuchte, Boden, Kultur, bearbeitet und geschützt in
  2/2/2/1/1 Bits. Four nutzt je ein Byte für die drei Werte und eines für
  beide Schalter. Sparse hält nur Abweichungen von null mit Zelladresse,
  Active ein Byte-Raster mit Belegungszähler pro aktivem Chunk. Der letzte
  Rückbau gibt das Raster frei. Dichte Felder und Sparse nutzen lineare
  Adressen in Chunkreihenfolge. Blocks zählt bei Active vorhandene Raster,
  bei den übrigen Böden die Zahl adressierbarer Chunks.
* B1 umfasst 16 × 12 × 11 Positionen. Sechs Bauphasen vom Bauplatz bis zur
  Ausstattung liefern den Hintergrund für 1 oder 8 Häuser. Über alle Phasen
  bleibt im ersten Haus eine Baustelle mit fehlendem Balken, geschlossener
  Türfläche und beschädigter Wand bestehen. Das erlaubt identische Eingriffe.
  Dieses Haus schneidet vier Chunks. Die übrigen Häuser variieren ihre Lage.
  Gespeichert werden die geschnittenen Teilvolumen, keine leeren ganzen Würfel.
* Field speichert 16 Bit je Position. Masks nutzt zwei Bits für Anwesenheit und
  Schaden, Groups einen Grundzustand je Bauteilart und Teilvolumen plus einzelne
  Ausnahmen. Beide teilen eine B1-Vorlage pro Welt, auch in der Datei. Ohne
  Ausnahmen gingen lokale Änderungen in Gruppen verloren. Fremde Bauteil-IDs
  außerhalb der Vorlage sind für beide verlustbehaftet und werden abgelehnt.
  Die Ergebnisse gelten nur für darstellbare B1-Zustände.
* Der Ablauf verwendet die Zugriffsfolge aus A4 mit Seed 1139 und die Schritte
  aus A6. Idle liest 1.024 Zellen ohne Änderungen. Water setzt 16 Feuchtewerte
  auf die höchste Stufe. Beam setzt 14 Zellen, Opening entfernt 2 × 4 und
  Repair löscht das Schadensbit. Nach jedem Schritt werden alle Zellen vor und
  nach dem Laden mit dem Referenzfeld verglichen. Load misst das Laden des
  Ausgangszustands aus einem Bytepuffer samt Prüfsumme ohne Dateisystemzugriff.

### Messgrenzen

Die v2-Matrix nutzt acht Aufwärmblöcke und 32 Zeitblöcke (Laden 20).
Smoke verwendet sechs bzw. drei Blöcke nach ebenso vielen Aufwärmblöcken.
Änderungen schließen die Rücksetzung ein. Bereits angelegte Kapazität kann erhalten bleiben. Die Kosten
für Aufbau und Lastwechsel bleiben von warmen Zugriffen getrennt. Median,
Maximum in Nanosekunden und allokierten Bytes beziehen sich auf
alle Stichproben je Fall und Vorgang. Zeitangaben enthalten Aufruf- und
Uhrenaufwand. Hohe Perzentile bleiben bei zu wenigen Prozessen offen.

Wie in A3 werden nach vollständiger Speicherbereinigung N und 2N unabhängige
Welten mit Index gemessen. Der Zuwachs je Welt wird gegen die Differenz von N
zum wieder geleerten Halter geprüft. So beeinflusst ein beim Aufbau freigegebener
alter Puffer die Schätzung nicht. Bei mehr als 5 % Abweichung oder Streuung
über die Serien bleibt der RAM-Vergleich offen. Allokationen zählen nur den
Messthread. LoadBudgetBytes addiert gehaltene Welt, Dateilänge und maximale
Ladeallokation als Planwert. PeakRss erfasst den gesamten Prozess einschließlich
Start, Kontrollwelten, Laufzeitumgebung und Protokollierung. Keine der beiden
Größen ist eine isolierte Messung der Speicherspitze eines Spiel-Frames.
Die älteren P10–P13-Playerzeiten und A4–A6-Wechselkosten sind wegen anderer
Aufgaben und Datentypen getrennt zu bewerten. VA2 misst keine Unity-Bildzeit.

## Unity-Selbsttest

Das eigenständige Editor-Projekt liegt unter `unity/VoxelBench`. Es braucht
auf dem Mac Unity **6000.3.21f1** (c02631ffc030) mit gültiger Lizenz, Python 3
und Git. Burst 1.8.30, Collections 2.6.8, Mathematics 1.3.3 und Test Framework
1.6.0 sind im Manifest und in der Paketsperre festgelegt. Am geprüften Editor
sind macOS Mono und IL2CPP (arm64, x64, Universal), Windows Mono, iOS und tvOS
vorhanden. Der Selbsttest braucht keinen Player und kein Spieleprojekt.

Im Repository-Stamm vor jedem Lauf die Last prüfen. Spiele haben Vorrang.
Bei konkurrierenden Builds oder unklarer Last warten. Den Editor für dieses
Projekt vorher schließen. Bei anderem Installationsort `UNITY_EDITOR` auf
die ausführbare Datei derselben Patchversion setzen.

```bash
export UNITY_EDITOR=/Volumes/Development/apps/UnityHub/Editors/6000.3.21f1/Unity.app/Contents/MacOS/Unity
python3 tools/run-unity.py
```

Der Standard **Smoke** prüft einmal die 14 B01-Dateien gegen das festgelegte
Manifest, 9.216 Zellen, 4.096 Koordinaten und Einzelantworten sowie zwölf
Rückgaben. Bei 16³ Sparse sind 54 Treffer, 215 belegte und 3.881 freie Zellen
zu erwarten. Die letzte Zeile nennt `artifacts/unity/<RunId>/result.json`.
Bei Erfolg sind Exitcode und `ExitCode` 0. Für jeden Fall in `Data.Cases` stimmen
`Actual` und `Expected` überein. `BenchHead` bezeichnet den Commit der Arbeitskopie,
lokale Änderungen sind darin nicht enthalten. Das lokale Editorprotokoll
kann Lizenzinformationen enthalten und bleibt außerhalb von Git.

`--profile Development` bleibt auf denselben einzelnen Durchgang begrenzt.
`--profile Benchmark --exclusive` setzt ein ausdrücklich bestätigtes freies
Zeitfenster voraus. Auch dort gibt es in P9 ausschließlich die Vorprüfung
ohne Zeitmessung oder Leistungswertung. Stress ist gesperrt. Der Starter
sperrt gleichzeitige Aufrufe in dieser Kopie und prüft vor dem Start auf
Buildprozesse und Ein-Minuten-Last. Ab 80 % der logischen CPU-Anzahl
(bei Benchmark 25 %) verschiebt er den Lauf. Diese konservative Schwelle
ist kein CPU-Prozentwert und ersetzt die eigene Lastprüfung nicht.

Für die isolierte Wiederholung eine frische Arbeitskopie ohne Library nutzen.
EditMode und Fehlerprobe nacheinander bei freiem Mac ausführen. Die Fehlerprobe
ändert nur eine temporäre Kopie. Sie muss mit Exitcode 1, SHA-256-Fehler
und einer neuen Ergebnisdatei enden. Falsche Aufrufparameter liefern Code 2.

```bash
tmp=$(mktemp -d)
"$UNITY_EDITOR" -batchmode -nographics -projectPath "$PWD/unity/VoxelBench" \
  -runTests -testPlatform EditMode -testResults "$tmp/edit.xml" -logFile "$tmp/edit.log"
mkdir "$tmp/reference" "$tmp/datasets"
cp -R reference/B01 "$tmp/reference/"
cp -R datasets/B01 "$tmp/datasets/"
printf '%064d  manifest.json\n' 0 > "$tmp/reference/B01/manifest.json.sha256"
python3 tools/run-unity.py --data-root "$tmp"
```

## Unity-Player mit Mono und IL2CPP

Mit den Voraussetzungen des Unity-Selbsttests, Apple Silicon, macOS-Player-Modulen,
Xcode für IL2CPP und dem .NET SDK 10. Die folgenden Befehle im Projektstamm
einzeln auf einem freien Mac ausführen. Spiele haben Vorrang. Vor jedem
Build und Lauf die Last prüfen. Bei unklarer Last oder anderen Builds warten.
Die beiden Starter verwenden dieselbe Sperre und prüfen auch auf lokale Player
unter `/Volumes/Unity/source`. Nach einem Build wartet der Starter bei Last bis
zu fünf Minuten auf einen freien Startzeitpunkt. Bei Abbruch bleibt der
angezeigte Arbeitsordner erhalten. Ein neuer Aufruf nutzt einen neuen Ordner.
Ist nach dem Build nur die Wartezeit abgelaufen, kann derselbe lokale Build
mit `python3 -B tools/run-player.py IL2CPP --resume <RunId>` starten
(für Mono das Backend ersetzen). Die RunId ist der Name des Laufordners.
Nur eigene vertrauenswürdige Builds mit `build.json` verwenden. Der Starter
prüft die Quell- und Binärprüfsummen und weist bereits gestartete Läufe ab.

```bash
dotnet build VoxelBench.slnx -c Release -m:1
dotnet test VoxelBench.slnx -c Release --no-build -m:1
cli=artifacts/bin/VoxelBench/release/VoxelBench.dll
dotnet "$cli" b01 verify .
python3 -B tools/run-player.py Mono
# Die letzte Ausgabezeile des Starters ist der vollständige Pfad zur smoke.json.
dotnet "$cli" player /pfad/zur/Mono/smoke.json
python3 -B tools/run-player.py IL2CPP
dotnet "$cli" player /pfad/zur/IL2CPP/smoke.json
```

Jeder Aufruf ohne `--resume` baut genau einen arm64-Release-Player in einer
frischen Projektkopie unter `artifacts/unity/<RunId>/`. Die leere Szene
und Backend-Einstellungen entstehen nur dort. Burst-Kompilierung ist aus.
Der Starter prüft Architektur, Laufkennung und Backend. Der Player prüft
Burst- und Development-Status, B01-Manifest und Dateihashes, jede Zelle und
Abfrage und alle Rückgaben vor der Kernmessung. Die beiden P8-Kerne Linear und
Words lesen die aus B01 kopierten Arrays. Die originalen VoxelNexus-Methoden
Full und Binary bleiben Teil der separaten .NET-Diagnose.

Der Import muss pro Backend **12/12 × Linear und Words** melden. Bei 16³ Sparse
sind jeweils 54 Treffer für IsSet, 215 belegte und 3.881 freie Zellen zu erwarten.
Der Import rekonstruiert B01, prüft die Matrix und die Statistik aus Rohzeiten
und archiviert `smoke.json` bytegleich mit `report.txt` unter
`artifacts/players/<Import-ID>/`. Derselbe Export ist erneut importierbar.
Fehlerhafte Daten liefern Code 1 ohne gültiges Archiv. Nur Exporte aus
vertrauenswürdigen Läufen verwenden. Die Build- und Player-Logs bleiben lokal.

Das Profil `unity-player-smoke-v1` dient der Korrektheitsprüfung. Keine
Leistungswertung oder Vermischung mit Editor-, .NET- oder Langprofilwerten.
`BenchHead` bezeichnet den Commit vor lokalen Änderungen. `SourceSha256`
bindet die sortierten relativen Dateinamen (UTF-8 und Nullbyte) und binären
SHA-256-Werte der Projektkopie vor dem Import. `RunnerSha256` gilt für die
Runtime-DLL bzw. die native GameAssembly. Die Ein-Minuten-Last vor Build
und Start ist jeweils eine Momentaufnahme.

* BuildNs umfasst Editorstart, Import und Build bis zum Editorende.
  StartupNs reicht vom Prozessaufruf bis zur Bereitschaftsdatei nach dem
  Laden der Szene und nutzt die Systemuhr samt Dateisystemlatenz.
* ValidationTicks umfasst B01-Lesen und Prüfung. TransferTicks erfasst
  getrennt die einmalige Aufbereitung von bool-, Wort- und Koordinatenarrays
  für alle vier Zustände. TimerHz gibt die Stoppuhrfrequenz an.
* Je Kern folgen auf die Korrektheitsprüfung drei weitere Aufwärmaufrufe
  (WarmupTicks) und fünf Stichproben mit je 16 Aufrufen (SampleTicks).
  Die Ablage jeder Rückgabe gehört zur Kernzeit. Die Prüfung aller Rückgaben
  und ihre Summe je Stichprobe (ReturnSums) folgen außerhalb des Zeitfensters.
  MedianNs und SampleSdNs sind Median und Stichprobenstandardabweichung in
  ns je 1.024 Abfragen bzw. je Zählung eines ganzen Chunks.
  Null Takte beim Aufwärmen bedeuten „unter Timerauflösung“. Jede
  Kernstichprobe muss positiv sein. Bei nur wenigen Takten pro Stichprobe
  prägt die Auflösung das Ergebnis stark.

## Native Unity-Player mit und ohne Burst (P11)

Voraussetzungen und Lastregeln wie beim [P10-Player](#unity-player-mit-mono-und-il2cpp).
Im Repository-Stamm jeweils **einen** Befehl ausführen und das Ende abwarten.
Für IL2CPP die gesamte Folge mit IL2CPP und der passenden P10-Datei wiederholen.
Der P10-Export kann aus dem vorherigen Abschnitt oder aus #1087 stammen.
Für eine Fortsetzung nach Lastpause dasselbe Backend und denselben
`--native`-Modus mit `--resume <RunId>` verwenden.

```bash
python3 -B tools/run-player.py Mono --native off
python3 -B tools/run-player.py Mono --native on
python3 -B tools/native_report.py artifacts/Mono.json --create /pfad/P10/smoke.json /pfad/off/smoke.json /pfad/on/smoke.json
python3 -B tools/native_report.py artifacts/Mono.json
python3 -B tests/verify-native.py artifacts/Mono.json
```

Der Starter liefert jeweils den genauen Pfad zu `smoke.json`. Die Auswertung
legt die drei Exporte als P10, Off und On in einer neuen Datei zusammen.
Zum erneuten Lesen genügt der vierte Befehl mit dem vorhandenen Dateipfad.
Nur vertrauenswürdige Exporte verwenden. Die Konsistenzprüfung kann keine
nachträglich vollständig gefälschten Laufdaten erkennen. Fehler ergeben
Exitcode 1. Das letzte Skript testet zusätzlich absichtlich beschädigte Kopien.

Je Backend müssen 12 Fälle × zwei Ansichten × zwei Modi vorliegen.
P10 dient separat als C#-Referenz. Nur Off und On desselben Layouts bei
gleichem Backend, Quellstand und gleicher Umgebung gegenüberstellen.
Es handelt sich um kurze Funktionskontrollen ohne Leistungswertung.

* NativeFullChunk liest ein Byte (0 oder 1) je Zelle. NativeBinaryChunk
  liest 64 Zellen je ulong, niedrigstes Bit zuerst. Die native Kopie gehört
  ausschließlich NativeChunks, einschließlich der XYZ-Abfragen. Die Ansichten
  gelten nur während des synchronen Zugriffs. Der Lauf gibt alle Puffer auch
  bei einem Fehler wieder frei. Die EditMode-Tests prüfen zusätzlich Teilwörter,
  ungültige Daten, Lebensdauer und GC.Alloc nach dem Aufwärmen.
* Das Profil `unity-native-smoke-v1` übernimmt die P10-Stichproben und Einheiten.
  ValidationTicks umfasst die B01-Prüfung. PreparationTicks misst das Einlesen
  der vier Zustände aus den geprüften Bytes in die P10-Arrays. CopyTicks umfasst
  Eingabeprüfung, Reservierung und Kopie der Belegungen und Abfragen in nativen
  Speicher. Beide Phasen gelten zusammen für alle Fälle. SampleTicks misst den
  seriellen Aufruf einschließlich Ansichten, Rückgabe und Ausführungssignal.
  Erst nach Kontrolle aller Zellen, Einzelantworten und Operationen wird gemessen.
* Mit Burst muss die arm64-Bibliothek im Player vorliegen. BuildLogSha256 und
  BurstLibrarySha256 verweisen auf die lokalen Buildbelege. Der Kerneinstieg
  setzt bei jedem Aufruf ein Signal, das eine mit BurstDiscard markierte
  Methode außerhalb von Burst überschreibt. Erwartet werden WithBurst im
  An-Lauf und WithoutBurst im Aus-Lauf. VerifiedCalls zählt pro Ergebnis eine
  Vorprüfung, drei Aufwärmaufrufe und 80 gemessene Rückgaben. Abweichungen
  verhindern den Export. Die Auswertung lehnt fehlende oder widersprüchliche
  Nachweise ab.
* ThreadAllocatedBytes bezieht sich auf alle fünf Stichproben samt Kontrolle.
  −1 bedeutet, dass der Thread-Zähler fehlt oder die Kontrollallokation von
  65.536 Bytes nicht erkannt hat. IL2CPP stellt diesen Zähler hier nicht bereit.
  HeapDeltaBytes zeigt die Änderung des gesamten verwalteten Heaps und
  HeapControlBytes den Ausschlag beim Kontrollobjekt. Eine Differenz von null
  belegt keine Allokationsfreiheit. Die Editorprüfung ergänzt diesen Befund.

## Burst direkt und mit Jobs (P12)

Auf einem freien Mac gelten die [Voraussetzungen des Player-Tests](#unity-player-mit-mono-und-il2cpp).
Im Repository-Stamm nacheinander ausführen. Für die Auswertung einer bereits
vorhandenen Datei genügt der zweite Befehl mit ihrem Pfad.

```bash
python3 -B tools/run-player.py Mono --jobs smoke
python3 -B tools/jobs_report.py /pfad/zur/smoke.json
python3 -B tests/verify-jobs.py /pfad/zur/smoke.json
```

Der erste Befehl baut einen arm64-Release-Player mit Burst. Die letzte Zeile
nennt den Export unter `artifacts/unity/<RunId>/`. Die Optionen `--jobs`
und `--native` schließen sich aus. Auch bei `--resume` muss das Profil stimmen.
Bei einem konkurrierenden Build oder Player den Lauf verschieben.
Nur eigene oder vertrauenswürdige Exporte auswerten.

Der kurze Standardfall für P12 ist **8³ Sparse CountSetBits**. Erwartet
werden sechs Zeilen mit je 16 Chunks und 27 belegten Zellen pro Chunk.
Für NativeFullChunk und NativeBinaryChunk werden dieselben Eingaben jeweils
direkt in einer Burst-Schleife (Direct), als einzelner Job (Serial) und als
paralleler Job (Parallel) gelesen. Parallel nutzt die Batchgröße 3. Sie gibt
die Granularität der Verteilung vor. Aus ihr und der verfügbaren Workerzahl
lässt sich die tatsächliche Auslastung einzelner Threads nicht ablesen.

Für einen gezielten Entwicklungsvergleich ersetzt `--jobs development`
den kurzen Fall durch die zwölf B01-Fälle mit 1, 16 und 256 Chunks.
Bei einem Chunk gilt Batchgröße 1, sonst werden 1, 3 und 8 separat geprüft.
Das ergibt 312 Zeilen über beide Layouts. Der Test von IsSet umfasst je
Chunk 1.024 Abfragen in Originalreihenfolge. Beide Zählungen lesen den
gesamten Chunk. Nur innerhalb derselben Operation, Daten, Größe, Anzahl,
Darstellung und Player-Konfiguration vergleichen.

* Alle drei Wege rufen denselben P11-Kern auf. Der Speicher je Chunk ist
  getrennt. Nur die unveränderlichen Koordinaten werden gemeinsam gelesen.
  Die Eingaben sind vor dem Start fertig. Jeder Index schreibt ausschließlich
  in sein eigenes Feld. Vor dem Lesen, Wiederverwenden und Freigeben sind
  alle Jobs abgeschlossen. Globale Worker-Einstellungen bleiben unverändert.
* Der Player prüft B01 und alle Einzelantworten vorab. Jede Ausführung
  kontrolliert außerhalb des Zeitfensters Index, Schreibzahl, Burst-Signal
  und Ergebnis pro Chunk. Erst nach vollständiger Prüfung enthält
  `Verified` die Chunkzahl und `Sum` die Summe aller Rückgaben.
  Die EditMode-Tests mischen zusätzlich Sparse und Checkerboard.
* Nach einer Vorprüfung und einem Aufwärmdurchgang folgen drei Stichproben
  mit rotierender Startreihenfolge. `TotalTicks` umfasst die direkte Schleife
  oder den Zeitraum von vor Schedule bis nach Complete. `ScheduleTicks`
  und `CompleteTicks` zeigen die beiden Aufrufdauern, beim direkten Weg
  jeweils −1 (nicht anwendbar). Complete kann neben Wartezeit auch Arbeit
  enthalten. Die Gesamtzeit wird direkt gemessen. Keine Teilzeiten addieren.
  B01-Prüfung und das Vorbereiten samt Kopieren bleiben separat.
* `tools/jobs_report.py` berechnet die Mediane und die
  Stichprobenstandardabweichung der Gesamtzeit aus Rohdaten. Bei N Chunks
  und einer medianen Gesamtdauer T in Sekunden gelten T × 10⁹ / N ns pro
  Chunk und N / T Chunks pro Sekunde. Bei höchstens einem Tick in einer
  Stichprobe entfallen beide Angaben. Fehlerhafte Exporte liefern Exitcode 1.
  Beide Profile dienen der Funktionsprüfung. Für eine Parallelisierungsschwelle
  fehlen wiederholte Messungen in exklusiven Zeitfenstern.

## Kopierkosten und Synchronisation (P13)

Auf dem Mac mit den [Voraussetzungen aus P10](#unity-player-mit-mono-und-il2cpp)
und /usr/bin/time im Projektstamm nacheinander ausführen. Für einen vorhandenen
vertrauenswürdigen Export genügen die letzten beiden Befehle mit dem Dateipfad.

```bash
python3 -B tools/run-player.py Mono --lifecycle smoke
python3 -B tools/lifecycle_report.py /pfad/zur/lifecycle.json
python3 -B tests/verify-lifecycle.py /pfad/zur/lifecycle.json
```

Der Starter prüft vor dem Build und jedem Prozess die Last. Er baut einmal
und startet denselben Release-Player viermal seriell. Bei Konkurrenz haben
Spiele Vorrang. Die letzte Ausgabezeile nennt den Export unter
`artifacts/unity/<RunId>/`. Die Unterordner enthalten Rohdaten und lokale
Protokolle. Nur einen noch ungestarteten Build mit demselben Backend und Profil
per `--resume <RunId>` fortsetzen. Keine Läufe mischen.

Jeder Schritt verarbeitet 16 unabhängige 8³-Sparse-Chunks mit CountSetBits.
Pro Chunk werden 27, 27, 29 und 483 belegte Zellen erwartet. Auf den
Erstaufbau folgt eine Abfrage ohne Änderungen. Dann wechseln die Zellen 63
und 64 an der Wortgrenze ihren Wert. Zuletzt wechseln alle 512 Zellen des
aktuellen Stands. Die Datenversionen sind 0, 0, 1 und 2. Die Änderung ist
ein vorgegebenes Ereignis. Eine Suche nach Unterschieden in unbekannten
Daten ist nicht enthalten.

| Strategie | Verhalten | Kopierte Eingabebytes für 16 Chunks, Linear | Words |
| --- | --- | --- | --- |
| Managed | Optimierte P10-Kerne im selben Player, direkt auf C#-Daten | 0/0/0/0 | 0/0/0/0 |
| Fresh | Jedes Mal neu reservieren, vollständig kopieren und freigeben | 8192/8192/8192/8192 | 1024/1024/1024/1024 |
| Persistent | Bei neuer Version vollständig kopieren | 8192/0/8192/8192 | 1024/0/1024/1024 |
| Ranges | Nur betroffene Bytes bzw. ganze Wörter ersetzen | 8192/0/32/8192 | 1024/0/256/1024 |

Die nativen Varianten verwenden P11 und P12 direkt, als seriellen Job und
als parallelen Job mit Batchgröße 3. Das ergibt mit der C#-Referenz 20 Zeilen.
Für die explizite Entwicklungsmatrix `--lifecycle development` statt
`--lifecycle smoke` einsetzen. Sie enthält alle zwölf B01-Fälle für 1, 16
und 256 Chunks mit paralleler Batchgröße min(3, N). Nur gleiche Fälle,
Layouts, Arbeitsmengen und Player vergleichen. Keine produktive Integration.

* Die Eingabe liegt bereits im gewählten Layout vor. Der Schritt beginnt
  vor dem Anwenden der Änderungen, beinhaltet ggf. Reservierung und Kopie,
  Ausführung, Jobabschluss, Rücklesen und Summieren. Die Folge umfasst
  alle vier Schritte einschließlich aller Freigaben. Divisor für ns/Chunk
  ist 4 × N. Schedule und Complete liegen innerhalb der Gesamtzeit.
  Complete kann Arbeit ausführen. Teilzeiten niemals auf die Gesamtzeit
  aufschlagen. Ein Strich bedeutet nicht anwendbar.
* Vorprüfung mit Zellvergleich, ein Aufwärmlauf und drei Messfolgen je
  Zeile. Der Player kontrolliert pro Chunk Index, Schreibzahl, Ausführungspfad
  und Rückgabe. Die Prüfung aller Rückgaben liegt außerhalb der Messung.
  Die Auswertung zeigt Mediane und die Stichprobenstandardabweichung der
  Folge. Zeitwerte nahe der Timerauflösung sind unsicher. Beide Profile
  dienen der Diagnose. Für das 30-%-Ziel fehlen unabhängige Wiederholungen
  unter exklusiver Lastkontrolle.
* Geänderte und belegte Zellen gelten je Chunk, Bytezahlen je Stapel.
  Die native Kapazität umfasst Nutzdaten, Ergebnisfelder und bei IsSet die
  Abfragen. Gehaltene Bytes zeigen die restliche Kapazität nach dem Schritt.
  Die Eingabekopie schließt Ergebnisrückgabe und Koordinaten aus. Keine
  Addition überlappender Angaben. Die absolute Prozessspitze in Byte
  umfasst beide Layouts, alle Wege der jeweiligen Strategie und den
  Player-Start. Sie ist kein Maß für die Größe einer Instanz.
* ThreadBytes zählt verwaltete Allokationen des aufrufenden Threads pro
  Folge nur bei erfolgreicher 64-KiB-Kontrollallokation. Sonst steht im
  Export −1 und im Bericht k.A. HeapDelta ist die Änderung des gesamten
  belegten verwalteten Heaps und kann auch negativ sein. Ein Wert von null
  belegt keine Allokationsfreiheit.

## Offline-Bericht

Nach dem Release-Build und den gewünschten Importen im Repository-Stamm ausführen.

```bash
dotnet run -c Release --no-build --project src -- report artifacts artifacts/VoxelBench.html
```

Die HTML-Datei lokal mit aktiviertem JavaScript öffnen. Alle Daten, Diagramme und
Filter sind eingebettet. Die Datei enthält auch Rechnerdaten und Warnungen.
Vor dem Weitergeben die Herkunftsangaben prüfen. Der Aufruf ersetzt die Zieldatei
und liest die Archive unter `runs`, `chunks`, `matrices`, `long-pilots`,
`long-matrices`, `memory` und `a3` erneut. Er startet keine Messung.
Die CLI meldet unvollständige oder beschädigte Importe im Bericht.
Für P5 muss die Zusammenfassung bytegenau zu den Rohdaten passen.
Gleiche Rohdaten zählen anhand von SHA-256 einmal. Für Matrizen zählt der Hash
der verketteten, sortierten Exporthashes. Widersprüchliche Laufbelege oder
verschiedene Rohdaten zur selben Lauf-ID schließen die betroffenen Läufe aus.

Profil und Fall auswählen, dann die Messgröße je Lauf einstellen. Wert und
Stichprobenstandardabweichung (SD) haben getrennte Balkenskalen je Fall und Einheit.
Der Wert ist der Median oder bei n = 1 der einzelne Messwert. Ein Strich zeigt
eine Datenlücke oder eine nicht bestimmbare Streuung. Bei Langmessungen zählen
die drei Startmediane. Bis zum Import einer vollständigen Langmatrix bleibt P4
als ausstehend markiert. Ein Pilot allein reicht dafür nicht.

**Details** zeigt den zeitlichen Verlauf der gewählten Variante über alle Läufe.
Nur übereinstimmende Profile, Fälle, Seeds, Messgrößen, Einheiten, Revisionen,
Verfahren und Umgebungen kommen dafür infrage. Die Historie zeigt Messzeiten
in UTC und die zugehörigen Importe. Kurzdiagnosen erlauben keine Rangfolge.
Die optionale Browserprüfung `node tests/verify-report.cjs` benötigt Playwright
mit Chromium und verwendet ausschließlich synthetische Daten.

## C#-Kurzdiagnose für B01

Im Projektstamm auf dem Mac mit .NET SDK 10, Python 3, Bash, Git, tar und
einem lokalen VoxelNexus-Klon ausführen. Erforderlich sind der B01-Commit
von VoxelNexus und Zugriff auf die Paketquellen oder ein vollständiger Cache.
Vor Build und Lauf Last und Spiele-Builds prüfen. Bei Konkurrenz oder unklarer
Last verschieben. Die Befehle nacheinander ausführen.

```bash
dotnet build VoxelBench.slnx -c Release -m:1
dotnet test VoxelBench.slnx -c Release --no-build -m:1
bash tools/run-managed.sh /pfad/zu/VoxelNexus
```

Der Helfer prüft die kopierten B01-Dateien per CLI und baut das Experiment
mit einem isolierten Archiv des festgelegten VoxelNexus-Commits. Vor der
ersten Messung müssen 9.216 Zellen, 4.096 Koordinaten und Einzelantworten
sowie alle 48 Rückgaben stimmen. Bei 16³ Sparse sind das 54 Treffer für
1.024 Abfragen und 215 belegte bzw. 3.881 freie Zellen im ganzen Chunk.
Die Ausgabe endet mit `B01 managed smoke OK: 12 cases x 4 variants` und dem
Pfad zu `artifacts/managed/run.*/smoke.json`. Zum erneuten Prüfen diese Datei
als erstes Argument an `python3 tests/verify-managed.py /pfad/zu/smoke.json .`
übergeben. Die erste Ausgabezeile des Helfers nennt den temporären Buildordner.

### Daten für den Player-Vergleich

`managed-smoke-v1` ist eine .NET-Diagnose ohne Leistungswertung. Die
Fallmerkmale Edge, Pattern, Type, Seed, Operation und Unit entsprechen B01.
ManifestSha256 bindet die Eingaben, Revision den VoxelNexus-Stand, BenchHead
den VoxelBench-Commit und RunnerSha256 die tatsächlich ausgeführte Labor-DLL.
Lokale Änderungen können vom Commit abweichen. RunId trennt Wiederholungen.
Für P10/P11 B01-Fälle anhand ihrer Merkmale und der Manifestprüfsumme
zuordnen. Player und .NET separat ausweisen. Die Kerne in
`unity/VoxelBench/Assets/Runtime/Kernels.cs` verwenden nur Arrays. Der
.NET-Helfer kopiert diese Datei in den isolierten Build und nutzt für die
Wortzählung `BitOperations.PopCount`. Unity nutzt dort `math.countbits`.

| Variante | IsSet | Zählen |
| --- | --- | --- |
| Full | Original-Indexer | Original-Enumeration von FullChunk |
| Binary | Original-IsSet | Original-Zählung gepackter 64-Bit-Wörter |
| Linear | direkter Index in bool[] | Schleife über je ein Byte pro Zelle |
| Words | Wortindex und Bitmaske | PopCount je ulong, letztes Teilwort maskiert |

Alle Varianten berechnen freie Zellen als Volumen minus belegte Zellen.
Binary zählt bereits wortweise. Full und Linear unterscheiden sich auch
durch die Enumeration. Der Vergleich Linear/Words ändert Speicherlayout
und Zählalgorithmus zugleich. Bei IsSet ändern die Kopien zusätzlich den
Zugriff auf die Koordinaten. Keine Einzelursache aus Laufzeiten ableiten.

`Preparation` enthält je Zustand getrennte Messungen. Setup umfasst beide
Originalsuiten einschließlich Hilfschunks, Koordinaten und Sollwerten.
FullToLinear kopiert über den öffentlichen Indexer. BinaryToWords packt
die öffentlichen Einzelantworten neu. CoordinatesToQueries kopiert die
1.024 Koordinaten für beide neuen IsSet-Varianten. Die internen Rohpuffer
bleiben unzugänglich. Datei-I/O und B01-Prüfung liegen außerhalb der Messung.

`Cases[].Core` misst wiederholtes Lesen einschließlich Methodenaufruf und
Ablage der Rückgabe. Je Phase drei Aufwärmaufrufe und fünf Stichproben
mit je einem Aufruf für Vorbereitung bzw. 16 für den Kern. Nur im
Messprozess ist die gestufte JIT-Kompilierung wie im Speicherprofil aus.
Nanoseconds und AllocatedBytes enthalten bereits auf **einen Aufruf**
normierte Values, Median und Stichprobenstandardabweichung SampleSd.
Ein Kernaufruf entspricht 1.024 Abfragen bzw. einer Zählung des ganzen
Chunks. Allokationen gelten für den aktuellen Thread. 0 B im Kern schließt
Kopierkosten nicht aus. Ein Prozess, kurze Stichproben, kein Abzug des
Messaufwands und keine belastbare Rangfolge.

## Original-Smoke reproduzieren

Bash auf macOS oder Linux mit Python 3, Git, /usr/bin/time und Lesezugriff auf
VoxelNexus und dessen Paketquellen. Ein vorhandener, vollständig bestückter
NuGet-Cache genügt ebenfalls. Nach dem Build oben im selben Verzeichnis ausführen.

```bash
set -euo pipefail
tmp=$(mktemp -d)
git clone --no-tags --no-checkout https://github.com/Taunaria/VoxelNexus.git "$tmp/nexus"
git -C "$tmp/nexus" checkout --detach a65c24eccb1128dd277074d41ad013b059f2ae96
(
  cd "$tmp/nexus"
  dotnet build benchmarks/VoxelNexus.Benchmarks -c Release -m:1
  LC_ALL=C python3 scripts/run-conversion-benchmarks.py --smoke --output "$tmp/smoke.jsonl"
)
case "$(uname)" in
  Darwin) ram=$(sysctl -n hw.memsize) ;;
  Linux) ram=$(awk '/^MemTotal:/ {printf "%.0f", $2 * 1024}' /proc/meminfo) ;;
esac
dotnet run -c Release --no-build --project src -- import "$tmp/smoke.jsonl" Release "$ram" | tee "$tmp/import.txt"
python3 tests/verify-smoke.py "$tmp/smoke.jsonl" "$(tail -1 "$tmp/import.txt")"
```

Der letzte Schritt vergleicht Rohkopie, Stichprobenzahl, Mediane, Prozessspitzen
und Zeitverhältnisse für alle acht Paare unabhängig mit Python.
`--smoke` begrenzt den Lauf auf 32 Messzeilen. Ohne diesen Schalter würde der
Runner 512 Fälle ausführen.

## Abdeckung am geprüften VoxelNexus-Stand

| Quelle | Abdeckung | Grenzen |
| --- | --- | --- |
| BinaryChunkHotPathBenchmarks | BinaryChunk und FullChunk&lt;bool&gt;, 16³ und 17×9×5, Sparse/Checkerboard/Full, CountSetBits, Union und AllSet | Kein Flex, keine uint32-Konvertierung, separate BenchmarkDotNet-Suite |
| ConversionBenchmarks | uint32, Kanten 8/16/32/64, acht Muster, ToFlex, ToFull und beide Roundtrips jeweils gegen naive Indexer-Kopie | BenchmarkDotNet ShortRun, keine Einzelzugriffe oder Prozessspitze im JSONL-Format |
| scripts/run-conversion-benchmarks.py | Je Größe und Muster acht Konvertierungen und acht sequenzielle/verteilte Lese- und Schreibfälle, fünf Stichproben je Prozess | Smoke nur 8³ Homogeneous und Random. Zugriffe pro access bleiben in der Rohdatei |

Der Import erwartet genau einen Lauf von environment bis finished. Er prüft die
vollständige Fallmenge des jeweiligen Modus, Einheit, Typ und Stichproben.
Die Paarbildung erfolgt über Kantenlänge, Muster und Operation mit oder ohne
Naive-Präfix. Laufzeitumgebung und Seed müssen im Paar übereinstimmen.
Fehlende, doppelte und unbekannte Fälle brechen den Import ab.

Zeitverhältnis = Median(ns/Chunk naiv) / Median(ns/Chunk optimiert).
Ein Wert über 1 bedeutet hier eine geringere optimierte Zeit. Bei Nenner 0
erscheint n/a. Allokationen sind der Median der auf dem aktuellen Thread
zugewiesenen Bytes pro Chunk. GC 0/1/2 zeigt separat die Mediane der
Speicherbereinigungen pro Chunk und Generation. Die absolute Prozessspitze
(RSS in Bytes) enthält auch Start, Eingabedaten, Prüfung und JIT-Kompilierung.
Die Speicherabschätzungen fullMemory/flexMemory bleiben in den Rohdaten.

## Chunk-Vergleich

Nach dem Release-Build im Repository-Stamm mit Bash, Git, tar, .NET SDK 10
und Zugriff auf die VoxelNexus-Paketquellen ausführen. Der angegebene lokale
Klon muss den Commit `a65c24eccb1128dd277074d41ad013b059f2ae96` enthalten.

```bash
set -euo pipefail
log=$(mktemp)
bash tools/run-chunk-pair.sh /pfad/zu/VoxelNexus | tee "$log"
dotnet run -c Release --no-build --project src -- chunks "$(tail -1 "$log")"
```

Der Standardlauf misst nur **8³ Sparse CountSetBits**. Der Helfer entpackt den
festen Commit per `git archive` in ein neues temporäres Verzeichnis und baut
`tools/ChunkPair` dort neben der Kopie. Der ursprüngliche Arbeitsbaum bleibt
unberührt. Die erste Ausgabezeile nennt das Verzeichnis mit dem Benchmark-Log,
die letzte den vollständigen JSON-Export. Das Verzeichnis bleibt zur Prüfung erhalten.

Für einen anderen einzelnen Fall dem Skript nach dem Repository-Pfad alle drei
Argumente übergeben, z. B. `16 Checkerboard IsSet`. Zulässig sind Kanten 8 und 16,
Sparse und Checkerboard sowie die folgenden Paare der regulären Suite.

| Operation | Originalmethoden | Bezugsgröße |
| --- | --- | --- |
| IsSet | Binary_IsSet und Full_IsSet | 1.024 Leseabfragen pro Aufruf |
| CountSetBits | Binary_CountSetBits und Full_CountSetBits | belegte Zellen im gesamten Chunk |
| CountClearBits | Binary_CountClearBits und Full_CountClearBits | freie Zellen im gesamten Chunk |

Die Leseabfragen treffen bei 8³ jede Zelle zweimal, bei 16³ nur das erste
Viertel. Die automatische Referenz der Zugriffsgruppe ist ein Schreibzugriff.
VoxelBench zeigt deshalb die beiden Methoden direkt nebeneinander.

Vor der Zeitmessung prüft der Helfer mit dem gemeinsamen Original-Setup alle
Zellen, beide Antworten je Koordinate gegen die erwartete Folge und die Rückgaben
der beiden Originalmethoden. Die Muster sind deterministisch (Offset 0).
Der Full-Export von BenchmarkDotNet 0.15.6 enthält keine Rückgaben. Der Helfer
speichert den Prüfbeleg neben dem Export als `<datei>.check.json` mit dessen SHA-256.
Nur zusammengehörige Dateien aus einem vertrauenswürdigen Lauf verwenden.
Fehlende Gegenstücke, Abweichungen oder beschädigte Daten führen zu Exitcode 1.

Jeder erfolgreiche Import bewahrt beide Dateien und `report.txt` unter
`artifacts/chunks/<ID>/` auf. Die elf übrigen Fälle sind als Lücken ausgewiesen.
Der Import prüft Median, Stichproben-Standardabweichung und Anzahl anhand von
`Nanoseconds / Operations` der Zeilen mit `Workload/Result`. Die Zeit gilt in ns
je Aufruf, die Allokation in Bytes je Aufruf. Kurze Iterationen können stark
streuen. Keine Hochrechnung auf andere Rechner oder Vermischung mit JSONL-Daten.

### Vollständige Matrix

Nach dem Release-Build im Repository-Stamm mit denselben Voraussetzungen wie
beim Einzelpaar ausführen. Auf dem Messrechner währenddessen keine weiteren
Benchmarks starten.

```bash
set -euo pipefail
log=$(mktemp)
bash tools/run-chunk-pair.sh /pfad/zu/VoxelNexus --matrix 2>&1 | tee "$log"
matrix=$(tail -1 "$log")
importlog=$(mktemp)
dotnet run -c Release --no-build --project src -- matrix "$matrix" | tee "$importlog"
# Optional mit Python 3.11 oder neuer
python3 tests/verify-matrix.py "$matrix" "$(tail -1 "$importlog")"
```

Der Runner misst nacheinander 8³ und 16³, jeweils Sparse und Checkerboard,
jeweils IsSet, CountSetBits und CountClearBits. Alle zwölf Paare stammen aus
derselben isolierten Quellkopie. Der Runner prüft auch die Koordinatenfolge.
Seine letzte Zeile nennt das Eingabeverzeichnis für `matrix`. Darin liegen
pro Paar der Full-Export `*.json`, der Prüfbeleg `*.json.check.json` mit
gemeinsamer Lauf-ID und SHA-256 für Export und Log sowie das Log `*.json.log`.

Der Import prüft die zwölf Kombinationen unabhängig von Dateinamen und
Reihenfolge. Er vergleicht zusätzlich die Rückgaben mit den Sollwerten des
festen Quellstands, den Laufkontext und die Zeitintervalle. Bei Lücken,
Duplikaten, Fehlern oder gemischten Läufen endet er mit Code 1 ohne Wertung.
Der ursprüngliche Messordner bleibt zur Fehlersuche erhalten.

Nur ein vollständiger Lauf erhält `artifacts/matrices/<ID>/report.txt`
und bytegleiche Belege in `raw/`. Dieses Unterverzeichnis lässt sich erneut
importieren. Die Berichte zeigen Warnungen aus den Logs und die Abdeckung
der Lesezugriffe. Zeit und Allokation gelten je 1.024 Abfragen bzw. je
ganzem Chunk. Fehlende Allokationswerte erscheinen als k.A. Auch eine
vollständige ShortRun-Matrix dient nur zur Diagnose auf diesem Rechner.
Das optionale Python-Skript prüft die Kopien, die zeitliche Reihenfolge und
die Rückgaben und rechnet die Statistik aus den Rohzeiten unabhängig nach.

### Langprofil und Wiederholbarkeit

Die kurze Diagnose erbt `[IterationSetup]` aus der Quellsuite. BenchmarkDotNet
0.15.6 führt damit im ShortRun nur einen Aufruf pro Iteration aus
(`InvocationCount=1`, `UnrollFactor=1`). Die drei Messwerte aus #1064
erlauben keine Aussage über die Wiederholbarkeit. Die Langmessung nutzt
eigene Benchmark-Methoden in `LongReads`. Sie rufen jeweils genau eine
unveränderte, nur lesende Originalmethode auf und geben deren Ergebnis zurück.
Die beiden Originalobjekte werden einmal im globalen Setup vorbereitet.
Gemessen wird wiederholtes Lesen, einschließlich der Kosten des Methodenaufrufs.
Die Bezugsgrößen und die Abdeckung von IsSet bleiben wie beim Einzelpaar.

Nach dem Release-Build wie oben ausführen. Zusätzlich werden `uptime` und
`shasum` benötigt. Auf dem Messrechner währenddessen keine weiteren Lasttests
starten. Für den Pilot allein genügt `--pilot`. `--long` enthält einen eigenen
Pilotlauf und führt nur bei Erfolg die zwölf Paare separat nacheinander aus.

```bash
set -euo pipefail
log=$(mktemp)
bash tools/run-chunk-pair.sh /pfad/zu/VoxelNexus --long 2>&1 | tee "$log"
matrix=$(tail -1 "$log")
dotnet run -c Release --no-build --project src -- long-matrix "$matrix"
```

Der Pilot prüft 8³ Sparse CountSetBits. Das Skript ruft dafür `long-pilot`
auf. Die CLI archiviert einen bestandenen Piloten unter `artifacts/long-pilots`
und eine vollständig erfasste Matrix unter `artifacts/long-matrices`. Die
Rohdaten jedes Laufs in `raw/` sind mit dem jeweiligen CLI-Befehl erneut
importierbar. Der erste Ausgabepfad des Skripts enthält auch bei Abbruch
die vorhandenen Rohdaten. Ein abgelehnter Pilot liefert Exitcode 1.
Die drei Profile ShortRun, Pilot und Langmatrix lassen sich nicht mischen.
Die Laufbelege enthalten den VoxelBench-HEAD zum Messzeitpunkt und zusätzlich
SHA-256 über den verketteten Runner-Quelltext (erst *.cs, dann *.csproj).
Lokale Änderungen können vom HEAD abweichen.

BenchmarkDotNet kalibriert die Aufrufzahl pro Methode und Prozess auf
500 ms Zielzeit. Tiered Compilation ist für diesen Job deaktiviert. Auf
macOS fordert der Messthread die Ausführungsklasse User Initiated an und
prüft die Einstellung. Prozesspriorität und die von `uptime` gemeldete
Systemlast sind Momentaufnahmen beim Setup. Die Last ist kein CPU-Prozentwert.
Das Protokoll dokumentiert auch fehlgeschlagene Prioritätserhöhungen.

Pro Methode gibt es drei Prozessstarts mit je fünf Aufwärm- und 15 Messiterationen.
Der Bericht prüft die tatsächliche Dauer anhand von Workload/Actual und die
Aufrufzahlen gegen das Prozesslog. Er verwendet für die Statistik je Start
Workload/Result nach Abzug des Messaufwands, pro Zeile Nanoseconds / Operations.
Kein automatisches Entfernen von Ausreißern. SD ist die Stichprobenstandardabweichung,
CV ist SD geteilt durch den Mittelwert. Die relative Spannweite ist die Differenz
zwischen größtem und kleinstem Startmedian geteilt durch den Median der drei
Startmediane. Die Allokation gilt je Aufruf für die gesamte Methode.

Sobald eine Messiteration unter 100 ms liegt, ein CV über 10 % liegt oder
die relative Spannweite 10 % übersteigt, entfällt die Leistungswertung für
das ganze Paar. Die 10-%-Regel ist eine konservative Warnschwelle. Die Matrix
zeigt solche Fälle zur Diagnose. Fehlende Starts, widersprüchliche Belege
und unvollständige Matrizen brechen den Import ab.

## Speicherprofil

Auf einem 64-Bit-Mac im Repository-Stamm mit .NET SDK 10, Python ab 3.11,
Git, tar, sysctl, /usr/bin/time und Zugriff auf die VoxelNexus-Paketquellen
ausführen. Keine parallelen Messaufträge starten. Der Helfer entpackt nur
den festen Commit `a65c24eccb1128dd277074d41ad013b059f2ae96` aus dem angegebenen
Klon und baut den Messläufer neben der Kopie in einem temporären Verzeichnis.

```bash
set -euo pipefail
dotnet build VoxelBench.slnx -c Release
dotnet test VoxelBench.slnx -c Release --no-build
log=$(mktemp)
python3 tools/run-memory.py /pfad/zu/VoxelNexus | tee "$log"
raw=$(tail -1 "$log")
result=$(mktemp)
dotnet run -c Release --no-build --project src -- memory "$raw" | tee "$result"
python3 tests/verify-memory.py "$raw" "$(tail -1 "$result")"
```

Der erste Ausgabepfad enthält auch bei Abbruch die bis dahin vorhandenen Daten.
Nur vollständige Läufe mit fünf Reihen zu je 72 Prozessen erhalten unter
`artifacts/memory/<Import-ID>/` eine unveränderte `memory.jsonl`, eine
`report.txt` und eine `summary.json` für die weitere Auswertung. Der Import
prüft Zeitfolge, IDs, Laufumgebung, Kontrollwerte, Paarbildung und Vollständigkeit.
Die Eingabe muss aus einem vertrauenswürdigen Lauf stammen. Die Prüfsumme
bindet die Zusammenfassung an die archivierten Bytes.

### Vergleich und Messgrenzen

Jede Reihe startet je Zustand und Variante einen eigenen Prozess. Die
Reihenfolge der beiden Varianten wechselt zwischen den Reihen. Die
Referenzprüfung kontrolliert die Zellwerte vor der Messung und bei uint32
auch nach den Zugriffen. Alle Zugriffsoperationen werden zuerst aufgewärmt.

* **bool** nutzt die vier P3-Zustände 8³ und 16³ mit Sparse und Checkerboard.
  Der Aufbau umfasst Konstruktor und Befüllung mit Offset 0. Die drei
  Originalmethoden pro Zustand messen die Allokation je 1.024 IsSet-Abfragen
  bzw. je Zählung des ganzen Chunks. Die Koordinaten decken bei 8³ jede Zelle
  zweimal, bei 16³ das erste Viertel ab. Der Aufbau der Benchmarksuite liegt
  außerhalb der Messung. Speicher wird pro Zustand nur einmal gewertet.
* **uint32** verwendet die vier Kanten und acht Muster der P0-Vollmatrix.
  Full entsteht mit `ConversionData.Full`, Flex mit `ChunkConverter.ToFlex`
  aus einem vorhandenen Full. Die Allokationen beim Aufbau gelten für diese
  unterschiedlichen Erzeugungswege. Jeder Lese- und Schreibdurchgang beginnt
  mit einem frischen Chunk und umfasst 4.096 Zugriffe mit Schritt 1 oder 4.051
  modulo Zellzahl. Schreibwerte wechseln zwischen 23 und 24. Gemessen wird
  der Zustand vor Änderungen. Schreiballokationen erscheinen separat.
* **Nutzdaten und Kapazität** folgen dem fixierten VoxelNexus-Modell.
  Dense ist die dichte Vergleichsgröße (1 bzw. 4 B je Zelle). Occupied
  zählt Werte ungleich null. Payload umfasst Base (ein Basiswert je Knoten)
  und ValueBuffer (gesamte Wertpuffer einschließlich freier Plätze).
  Binary reserviert 8 B pro angefangenen 64 Zellen. Flex kann homogene
  Bereiche ohne Wertpuffer darstellen. ChildReferences zählt nur die
  Verweisplätze. Objektköpfe, weitere Felder, Metadaten und Ausrichtung sind
  darin nicht enthalten. Die Größen überlappen und dürfen nicht summiert werden.
* **Gehaltene Bytes** sind eine Schätzung des zusätzlichen verwalteten
  Speichers pro Instanz. Vor jedem Prozessfall müssen 64 isolierte 4-KiB-Arrays
  denselben Heap-Zuwachs wie ihre Allokation einschließlich Header ergeben.
  Nach Aufwärmen und vollständiger GC wird die Heapgröße abzüglich
  Fragmentierung bei 0, N und 2N lebenden Chunks sowie nach Leeren desselben
  Halters erfasst. N beträgt 256, 64, 8 bzw. 2 bei Kanten 8, 16, 32 bzw. 64.
  Der Zuwachs von 0 bis 2N geteilt durch 2N schließt konstant gehaltene Quellen
  und geteilte Daten aus. Das Speichermodell zählt Referenzen innerhalb einer
  Wurzel nur einmal. Die Einzelmodelle werden nicht über Wurzeln summiert.
  Nicht positive oder unplausible Zuwächse, mehr als 5 % Abweichung der
  zweiten Stufe oder des Rückstands bezogen auf die erste Stufe sowie eine
  Spannweite über 5 % des Medians führen zu k.A. Die Grenze ist eine
  Plausibilitätsregel. Rohwerte bleiben erhalten.
* **Allokationen** sind Differenzen von `GC.GetAllocatedBytesForCurrentThread`
  für den Aufbau bzw. die Operation. Der Leeraufruf muss 0 B ergeben.
  Temporäre Objekte zählen mit, andere Threads und native Allokationen
  bleiben außen vor. PeakRss ist die absolute Prozessspitze in Bytes laut
  `/usr/bin/time -l` einschließlich Start, Referenzen, Kontrollen und GC.

### Datenaustausch

Das Profil `memory-v1` liefert Context mit RunId, UTC, Quellständen,
Hardware und Konfiguration. RunnerSha256 bezieht sich auf die verketteten
Bytes von run-memory.py, ChunkMemory.csproj und Program.cs des Messläufers.
BenchHead bezeichnet den Stand vor etwaigen lokalen Änderungen.
Je RunId und SHA-256 nur einen Import berücksichtigen. Gleiche RunId mit
abweichendem Hash als Konflikt behandeln. Cases enthält Typ, Variante,
Erzeugungsweg, Kante, Muster, Seed, Belegung, Instanzzahl und Warnungen.
Metrics enthält pro Name und Unit die Anzahl gültiger Werte, Median und
Stichprobenstandardabweichung über fünf Starts. B/Zelle bezieht sich auf
das ganze Volumen. Bei fehlender Prozessspitze oder unsicherer Schätzung
bleiben die betroffenen Kennzahlen null. Eine echte 0 ist ein Messwert.
Nur gleiche Profile, Typen, Muster, Operationen, Einheiten und kompatible
Umgebungen vergleichen. Das Speicherprofil gibt keine Laufzeitbewertung ab.
