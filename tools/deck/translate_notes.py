"""Write a copy of the deck with English speaker notes.

Usage: python tools/deck/translate_notes.py <deck.pptx> <deck-en.pptx>

Notes that contain Cyrillic are replaced with the matching entry of NOTES_EN (notes_en.py),
looked up by slide title. Notes already in English and slides without notes are left as they are.
The slides themselves are not touched.
"""

import copy
import os
import re
import sys

from lxml import etree
from pptx import Presentation

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from notes_en import NOTES_EN  # noqa: E402

A = "{http://schemas.openxmlformats.org/drawingml/2006/main}"
CYRILLIC = re.compile("[\u0400-\u04ff]")
TOKEN = re.compile(r"(\{/?[ib]\}|\n)")


def slide_title(slide):
    t = slide.shapes.title
    return t.text_frame.text.strip() if t is not None and t.has_text_frame else ""


def base_run_props(paragraph):
    """The rPr of the first run, without bold, italic and proofing flags, set to English."""
    run = paragraph.find(A + "r")
    rpr = run.find(A + "rPr") if run is not None else None
    rpr = copy.deepcopy(rpr) if rpr is not None else etree.Element(A + "rPr")
    for attr in ("b", "i", "err", "dirty", "sz"):
        rpr.attrib.pop(attr, None)
    rpr.set("lang", "en-US")
    for child in list(rpr):
        if child.tag in (A + "latin", A + "cs", A + "ea"):
            rpr.remove(child)
    return rpr


def write_notes(text_frame, text):
    body = text_frame._txBody
    paragraphs = body.findall(A + "p")
    first = paragraphs[0]
    for extra in paragraphs[1:]:
        body.remove(extra)
    rpr = base_run_props(first)
    end = first.find(A + "endParaRPr")
    for child in list(first):
        if child.tag != A + "pPr":
            first.remove(child)

    bold = italic = False
    for token in TOKEN.split(text):
        if token in ("{b}", "{/b}"):
            bold = token == "{b}"
        elif token in ("{i}", "{/i}"):
            italic = token == "{i}"
        elif token == "\n":
            br = etree.SubElement(first, A + "br")
            br.append(copy.deepcopy(rpr))
        elif token:
            run = etree.SubElement(first, A + "r")
            props = copy.deepcopy(rpr)
            if bold:
                props.set("b", "1")
            if italic:
                props.set("i", "1")
            run.append(props)
            etree.SubElement(run, A + "t").text = token
    if end is not None:
        end.set("lang", "en-US")
        first.append(end)


def main(source, target):
    deck = Presentation(source)
    used = {}
    missing = []
    replaced = 0
    for number, slide in enumerate(deck.slides, 1):
        if not slide.has_notes_slide:
            continue
        frame = slide.notes_slide.notes_text_frame
        if frame is None or not CYRILLIC.search(frame.text):
            continue
        title = slide_title(slide)
        entry = NOTES_EN.get(title)
        if isinstance(entry, list):
            index = used.get(title, 0)
            used[title] = index + 1
            entry = entry[index] if index < len(entry) else None
        if entry is None:
            missing.append(f"{number}: {title or '(no title)'}")
            continue
        write_notes(frame, entry)
        replaced += 1
    if missing:
        sys.exit("No English notes for slides:\n  " + "\n  ".join(missing))
    deck.save(target)
    print(f"{replaced} notes translated, saved {target}")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
