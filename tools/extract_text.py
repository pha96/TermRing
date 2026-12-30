"""Reads PDF files for Term Ring.

Usage:  python extract_text.py <list file> [--no-ocr]
        python extract_text.py --check        (says whether PyMuPDF can be used)

The list file (UTF-8) has one line per PDF:  <pdf path> TAB <output path>
The text of each PDF is written to its output path, one paragraph per line:  <page number> TAB <text>
A word that was broken at the end of a line keeps a soft hyphen (U+00AD) at the break, so that the reader of the text
can decide whether the hyphen belongs to the word (self-aggregation) or not (aggre-gation).
One line of progress is printed per file:
    OK   TAB <line number> TAB <pages> TAB <characters> TAB text | ocr | empty
    ERR  TAB <line number> TAB <message>
and, before a scanned PDF is read by OCR, which can take minutes:
    OCR  TAB <line number> TAB <pages>
Needs PyMuPDF (pip install pymupdf). Scanned PDFs without a text layer are read with the OCR engine built into
Windows 10 and 11 (--no-ocr skips that); up to four readers work side by side. Nothing is sent anywhere.
"""
import os
import re
import sys

try:
    import pymupdf
except ImportError:  # PyMuPDF before version 1.24.3 is imported under its old name
    import fitz as pymupdf

REF_HEAD = re.compile(r"^\s*(\d+\.?\s*)?(references|reference list|references and notes|bibliography|literature cited|works cited)\s*$", re.I)
REF_MARK = "\x00REF"
STAMP = re.compile(r"brought to you by|unauthenticated\s*\|\s*downloaded|downloaded from https?://|\u00a9|all rights reserved|^\s*\d+\s*$", re.I)
LIGATURES = {chr(0xFB00): "ff", chr(0xFB01): "fi", chr(0xFB02): "fl", chr(0xFB03): "ffi", chr(0xFB04): "ffl", chr(0xAD): ""}
SHY = chr(0xAD)
BREAK = re.compile(r"([A-Za-z])[-\u2010\u2011]\n([a-z])")


def clean_block(text):
    for k, v in LIGATURES.items():
        text = text.replace(k, v)
    text = BREAK.sub(lambda m: m.group(1) + SHY + m.group(2), text)  # a word broken at a line end
    text = re.sub(r"\s*\n\s*", " ", text)
    return re.sub(r"[ \t\r\f\v]+", " ", text).strip()


def squeeze(raw):
    return re.sub(r"\d+", "#", re.sub(r"\s+", " ", raw)).strip().lower()


def join(paras):
    """Drops the reference list and joins a paragraph that continues across a column or page break."""
    marks = [i for i, p in enumerate(paras) if p[1] == REF_MARK]
    if marks and marks[-1] > len(paras) * 0.4:  # everything after the last "References" heading in the later part
        paras = paras[: marks[-1]]
    paras = [p for p in paras if p[1] != REF_MARK]
    out = []
    for page, p in paras:
        if out and len(out[-1][1]) > 200 and re.match(r"[a-z]", p):
            last = out[-1][1]
            if re.search(r"[A-Za-z][-\u2010\u2011]$", last):
                out[-1] = (out[-1][0], last[:-1] + SHY + p)
                continue
            if re.search(r"[a-z,]$", last):
                out[-1] = (out[-1][0], last + " " + p)
                continue
        out.append((page, p))
    return out


def open_pdf(path):
    """Opens a PDF. What cannot be opened is reported in plain words, without the long message of the library."""
    if os.path.getsize(path) == 0:
        raise ValueError("the file is empty")
    try:
        doc = pymupdf.open(path)
    except Exception:
        raise ValueError("the file is damaged, or is not a PDF")
    if doc.needs_pass:
        doc.close()
        raise ValueError("the PDF is protected by a password")
    return doc


def extract(path):
    paras = []
    with open_pdf(path) as doc:
        pages = doc.page_count
        blocks = [[b[4] for b in page.get_text("blocks", sort=False) if b[6] == 0] for page in doc]
    # blocks that come back on many pages are running headers, footers and the stamp of the publisher in the margin
    seen = {}
    for page_blocks in blocks:
        for k in {squeeze(r) for r in page_blocks if len(r) < 1500}:
            seen[k] = seen.get(k, 0) + 1
    repeated = {k for k, n in seen.items() if n >= max(3, 0.25 * pages)}
    for number, page_blocks in enumerate(blocks, 1):
        for raw in page_blocks:
            if len(raw) < 1500 and squeeze(raw) in repeated:
                continue
            if len(raw) < 300 and STAMP.search(raw):
                continue
            lines = [l for l in raw.split("\n") if l.strip()]
            if len(lines) == 1 and REF_HEAD.match(lines[0]):
                paras.append((number, REF_MARK))
                continue
            t = clean_block(raw)
            if t:
                paras.append((number, t))
    return join(paras), pages


# Scanned PDFs have no text layer. They are read with the OCR engine that is built into Windows 10 and 11.
OCR_PS = r"""
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null = [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType = WindowsRuntime]
$null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Foundation, ContentType = WindowsRuntime]
$null = [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime]
$null = [Windows.Globalization.Language, Windows.Foundation, ContentType = WindowsRuntime]
$asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
function Await($op, $type) { $t = $asTask.MakeGenericMethod($type).Invoke($null, @($op)); $t.Wait(); $t.Result }
$engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage([Windows.Globalization.Language]::new('en-US'))
if (-not $engine) { $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages() }
if (-not $engine) { Write-Error 'no OCR language installed'; exit 3 }
$n = [int]$env:TERMRING_OCR_N; if ($n -lt 1) { $n = 1 }; $k = [int]$env:TERMRING_OCR_K
Get-ChildItem $env:TERMRING_OCR_DIR -Filter *.png | Sort-Object Name | Where-Object { ([int]$_.BaseName % $n) -eq $k } | ForEach-Object {
  $file = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync($_.FullName)) ([Windows.Storage.StorageFile])
  $stream = Await ($file.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
  $dec = Await ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
  $bmp = Await ($dec.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
  $res = Await ($engine.RecognizeAsync($bmp)) ([Windows.Media.Ocr.OcrResult])
  [System.IO.File]::WriteAllText($_.FullName + '.txt', (($res.Lines | ForEach-Object { $_.Text }) -join [char]10), [System.Text.Encoding]::UTF8)
  $stream.Dispose()
}
"""


def column_split(page):
    """(x, y): the gap between two text columns and where the columns start below a full-width title block; None for a single column."""
    pix = page.get_pixmap(dpi=40, colorspace=pymupdf.csGRAY)
    w, h, s = pix.width, pix.height, pix.samples
    rows = range(int(h * 0.15), int(h * 0.9))
    white = [sum(1 for y in rows if s[y * pix.stride + x] > 190) / max(1, len(rows)) for x in range(w)]
    body = sorted(white[int(w * 0.12): int(w * 0.88)])
    typical = body[len(body) // 2]
    best = max(range(int(w * 0.42), int(w * 0.58)), key=lambda x: white[x])
    if white[best] >= 0.8 and white[best] >= typical + 0.2:
        top = 0
        for y0 in range(int(h * 0.05), int(h * 0.6)):  # a title or abstract across both columns ends where the gap becomes clean
            below = range(y0, int(h * 0.9))
            if sum(1 for y in below if s[y * pix.stride + best] > 190) >= 0.985 * len(below):
                top = y0 if y0 > int(h * 0.15) else 0
                break
        r = page.rect
        return r.x0 + r.width * (best + 0.5) / w, r.y0 + r.height * top / h
    return None


def sweep_old_pages(folder):
    """Removes the page pictures that a scan left behind when it was stopped in the middle of a scanned PDF."""
    import shutil
    import time

    try:
        for name in os.listdir(folder):
            full = os.path.join(folder, name)
            if name.startswith("termring_ocr_") and os.path.isdir(full) and time.time() - os.path.getmtime(full) > 6 * 3600:
                shutil.rmtree(full, ignore_errors=True)
    except OSError:
        pass


def ocr(path):
    """Paragraphs of a scanned PDF as (page, text); an empty list when Windows OCR is not available."""
    import shutil
    import subprocess
    import tempfile
    import time

    if os.name != "nt":
        return []
    sweep_old_pages(tempfile.gettempdir())
    tmp = tempfile.mkdtemp(prefix="termring_ocr_")
    try:
        page_of = []
        with pymupdf.open(path) as doc:
            for number, page in enumerate(doc, 1):
                r = page.rect
                gap = column_split(page)
                if gap is None:
                    parts = [r]
                else:
                    x, y = gap
                    parts = [pymupdf.Rect(r.x0, y, x, r.y1), pymupdf.Rect(x, y, r.x1, r.y1)]
                    if y > r.y0:
                        parts.insert(0, pymupdf.Rect(r.x0, r.y0, r.x1, y))
                for part in parts:
                    page.get_pixmap(dpi=220, clip=part, colorspace=pymupdf.csGRAY).save(os.path.join(tmp, "%05d.png" % len(page_of)))
                    page_of.append(number)
        # the pages are shared out among a few readers that work side by side: page k goes to reader k mod n
        workers = max(1, min(4, (os.cpu_count() or 2) // 2, len(page_of)))
        readers = []
        for k in range(workers):
            env = dict(os.environ, TERMRING_OCR_DIR=tmp, TERMRING_OCR_N=str(workers), TERMRING_OCR_K=str(k))
            readers.append(subprocess.Popen(["powershell", "-NoProfile", "-NonInteractive", "-Command", OCR_PS], env=env,
                                            stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL))
        stop_at = time.time() + 3600
        for reader in readers:
            try:
                reader.wait(timeout=max(1.0, stop_at - time.time()))
            except subprocess.TimeoutExpired:
                reader.kill()
        paras = []
        for i, number in enumerate(page_of):
            f = os.path.join(tmp, "%05d.png.txt" % i)
            if os.path.exists(f):
                with open(f, encoding="utf-8-sig") as fh:
                    t = clean_block(fh.read())
                t = re.sub(r"[^.]{0,80}unauthenticated.{0,60}?UTC", " ", t, flags=re.I).strip()  # download stamp in the page margin
                if t:
                    paras.append((number, t))
        return paras
    except Exception:
        return []
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


def main():
    for stream in (sys.stdout, sys.stderr):  # file names with characters the console code page lacks must not stop the run
        try:
            stream.reconfigure(encoding="utf-8", errors="replace")
        except Exception:
            pass
    if "--check" in sys.argv:  # asked by Term Ring before a scan: can this Python read PDFs?
        print("TERMRING_OK PyMuPDF " + getattr(pymupdf, "__version__", getattr(pymupdf, "VersionBind", "?")) + ", Python " + sys.version.split()[0])
        return
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    use_ocr = "--no-ocr" not in sys.argv
    with open(args[0], encoding="utf-8-sig") as f:
        jobs = [line.rstrip("\r\n").split("\t") for line in f if line.strip()]
    for number, job in enumerate(jobs, 1):
        try:
            src, dst = job[0], job[1]
            paras, pages = extract(src)
            kind = "text"
            chars = sum(len(p[1]) for p in paras)
            if chars < 200 * max(1, pages) and use_ocr:
                print("OCR\t%d\t%d" % (number, pages), flush=True)
                read = ocr(src)
                if sum(len(p[1]) for p in read) > chars:
                    paras, kind = read, "ocr"
                    chars = sum(len(p[1]) for p in paras)
            if chars == 0:
                kind = "empty"
            os.makedirs(os.path.dirname(os.path.abspath(dst)), exist_ok=True)
            with open(dst, "w", encoding="utf-8", newline="\n") as f:
                for page, text in paras:
                    f.write("%d\t%s\n" % (page, text))
            print("OK\t%d\t%d\t%d\t%s" % (number, pages, chars, kind), flush=True)
        except Exception as e:  # a damaged or protected PDF must not stop the scan
            print("ERR\t%d\t%s" % (number, re.sub(r"\s+", " ", str(e))[:300]), flush=True)


if __name__ == "__main__":
    main()
