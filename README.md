# VoxelBench

Die .NET-10-CLI importiert pro Aufruf entweder eine vollständige JSONL-Datei des
VoxelNexus-Runners für Full/Flex-Konvertierungen (#414), ein geprüftes
[BenchmarkDotNet-Paar](#chunk-vergleich), die [vollständige Matrix](#vollständige-matrix)
oder Messdaten aus dem [Langprofil](#langprofil-und-wiederholbarkeit)
für BinaryChunk und FullChunk&lt;bool&gt;.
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
