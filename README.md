# Term Ring

Term Ring reads the PDF files of a folder and draws the terms they use as a graph of rings.
Plain words lie in the middle, every ring further out holds more specialized terms, and an arrow runs
from a simpler term to a term that is built on it (wave -> Kelvin wave -> convectively coupled Kelvin wave).
The graph can be edited, exported and imported.

Everything happens on this computer. The terms are found by counting and by rules: the program
holds no AI model and no network code, and nothing is sent anywhere.

## Start

Run `TermRing.exe`. It needs Windows 10 or 11; the .NET Framework 4 it uses is part of Windows.

Scanning PDFs needs two more things. The program looks for them and says what is missing; it installs nothing itself.

- Python 3 (python.org)
- the Python package PyMuPDF: `python -m pip install pymupdf`

If Python is installed in an unusual place, write the full path of python.exe into a file named `python.txt` next to
TermRing.exe. Opening, editing, importing and exporting graphs need no Python.

## Use

**Scan.** File > Scan a folder of PDFs (Ctrl+N), or drop a folder on the window. Choose the folder, whether its
subfolders count, and how many terms the graph should have (30 to 600; about 250 fill the rings well).
Stop ends a running scan; the PDFs read so far stay stored, so the next scan goes on from there.

**Look.** Drag the background to move, turn the wheel to zoom, Ctrl+0 to fit. Point at a term to light up its
neighbours; click it to light up its whole chain, from the plain words it rests on to the terms built on it.
The panel on the right shows how often the term is used, the documents that use it and sentences from them.
Double-click a document or a sentence to open the PDF (at the page of the sentence where the PDF viewer allows it).
View > Arrange in layers, or freely, shows the same graph in another shape; F5 lays it out again.

**Edit.** Double-click empty space to add a term. Right-drag from one term to another to link them.
Right-click a term or a link to rename it, change its level, reverse it, pin it or delete it.
Edit > Names of the levels renames the five rings. Ctrl+Z undoes, also a scan or an import.

**Export and import.** File > Export graph (Ctrl+E) and File > Import graph (Ctrl+O), or drop a graph file on the window.
When a graph is on screen, an import asks whether to replace it or to merge the two: a merge keeps your terms,
adds the new terms and links, and knows a term again by its name or by its abbreviation.

| File | Use it for | What it keeps |
|---|---|---|
| `.json` | keeping a graph, passing it on | everything: terms, levels, notes, counts, other ways of writing, documents, sentences with their page, links, names of the levels, places, arrangement |
| `.graphml` | Gephi, yEd, Cytoscape, NetworkX | terms, levels, notes, counts, other ways of writing, one sentence per term and per link, links, names of the levels, places. Not the list of documents and not the pages. |
| `.csv` | a spreadsheet | two tables, `name.terms.csv` and `name.links.csv`: terms, levels, notes, counts, one sentence, links. Not the places: an imported table is laid out in rings anew. |
| `.png` | a picture of the view (File > Export picture) | cannot be imported |

Import also reads the `graph.json` of the two earlier word-graph programs, node-link JSON as written by D3 and NetworkX,
GraphML written by other programs, and a plain CSV table of pairs (`from,to`). A graph that says nothing about
levels gets its levels from its links.

`examples\Seft-aggregation.json` is a graph made by a scan of 18 papers; File > Import graph opens it. The sentences quoted from the papers are left out of it.

The graph on screen is kept in `graph.json` next to the program and opens again at the next start.

## How the graph is made

1. **Reading.** Each PDF is turned into text by a short Python program that TermRing.exe carries inside it
   (`tools\extract_text.py`, it uses PyMuPDF). Running page headers, stamps of the publisher and the reference list
   are left out. A scanned PDF (pictures of pages) is read with the text recognition that is part of Windows.
2. **Terms.** The program counts every group of one to five words. Plural, British and American spelling and
   hyphen variants count as one word, and an abbreviation counts with the words it stands for when a document
   defines it, as in "moist static energy (MSE)". A group becomes a term when it is frequent, spread over the
   documents, a group of nouns (word lists and rules decide that) and not just a piece of a longer term.
3. **Levels.** An everyday word is level 1, a general word of science level 2, any other single word level 3.
   A term of several words lies one level above the highest of its words and of the terms it is built on.
4. **Links.** "built on": a term contains another term (wave -> Kelvin wave) or belongs to its word family.
   "example of": a sentence says so ("waves such as Kelvin waves"). "used together": two terms stand in one
   sentence far more often than by chance.

The word lists are the text files in `words\` and the rules are in `src\TermMiner.cs`; both are built into the exe.
They were written while the program was developed. When the program runs, no AI model takes part in any step.

## Limits

- The word lists and rules are made for **English**. A PDF in another language is left out and named after the scan.
- Levels are estimates from word lists and from how terms are built. Change them where you disagree.
- The result is as good as the text in the PDF. Formulas are not understood, and text recognition of scanned pages makes mistakes.
- A term must be used several times to be found; the larger the folder, the more often. Rare terms are missing.
- Generic phrases (special case, starting point) can slip in, mostly in folders that mix several subjects. Delete them with Del.
- Password-protected and damaged PDFs are skipped and named after the scan.

## Speed

Measured on the computer the program was built on:

| Folder | Words | First scan | Again |
|---|---|---|---|
| 18 papers | 150,000 | 5 s | 1 s |
| 87 papers | 760,000 | 35 s | 2 s |
| 133 textbooks, 2.3 GB, text recognition off | 15,400,000 | 3 min 40 s, 425 MB of memory | |
| the same, with text recognition for its 15 scanned books | | 40 min, measured with one reader. The program now uses four, which took a 720-page scanned book from 9 min 30 s to 5 min 50 s; the whole folder was not timed again. | |

Scanned PDFs are by far the slowest part. Untick "Read scanned PDFs" in the scan dialog to skip them.

## Where things are stored

- `graph.json` next to TermRing.exe: the graph on screen.
- `%LOCALAPPDATA%\TermRing\cache`: the text of the PDFs scanned so far, so that the next scan is quick.
  File > Clear the stored text of scanned PDFs removes it; text not used for 180 days is removed by itself.
- `%LOCALAPPDATA%\TermRing\settings.json`: the folder scanned last and the choices of the scan dialog.
- `%LOCALAPPDATA%\TermRing\reader\extract_text.py`: the copy of the PDF reader that Python runs.

## Command line

```
TermRing.exe <graph file or folder>
TermRing.exe --scan <folder> <out.json|.graphml|.csv> [terms] [--no-ocr] [--flat]
TermRing.exe --convert <graph file> <out.json|.graphml|.csv|.png>
TermRing.exe --render <out.png> <graph file> [term] [select|hover] [rings|layers|free] [WIDTHxHEIGHT]
TermRing.exe --selftest <out.txt>
```

`--scan` also writes `<out>.report.txt`: what was read, what was left out, every term with its counts and every link
with its sentence. `--flat` leaves the subfolders out. When a run fails, the reason is in `<out>.error.txt` and the exit code is 1.

## Build

`build.cmd` builds TermRing.exe with the C# compiler that is part of Windows. No other tools are needed.

| Path | What it is |
|---|---|
| `src\TermMiner.cs`, `src\Text.cs` | finding the terms, levels and links |
| `src\Scanner.cs` | finding the PDFs, running the reader, the stored text |
| `src\Exchange.cs` | export, import, merge |
| `src\GraphView.cs` | drawing and arranging the rings |
| `src\MainForm.cs`, `src\Dialogs.cs` | the window |
| `src\Model.cs` | the graph and its JSON file |
| `src\SelfTest.cs` | the checks behind `--selftest` |
| `tools\extract_text.py` | the PDF reader |
| `words\*.txt` | the word lists |
