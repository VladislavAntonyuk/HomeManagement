"""Rebuilds the .NET Conf 2026 Ukraine deck: generated slides are regenerated, the authors' own slides and media are kept.

Usage: python tools/deck/build.py "<input deck>" "<output deck>" tools/deck
"""
import copy, re, sys, os
from pptx import Presentation
from pptx.util import Inches, Pt, Emu
from pptx.dml.color import RGBColor
from pptx.enum.shapes import MSO_SHAPE, MSO_CONNECTOR
from pptx.enum.text import PP_ALIGN, MSO_ANCHOR
from pptx.oxml.ns import qn
from lxml import etree
from PIL import Image, ImageDraw, ImageFont

SRC, OUT, WORK = sys.argv[1], sys.argv[2], sys.argv[3]
ICON_DIR = os.path.join(WORK, "icons"); os.makedirs(ICON_DIR, exist_ok=True)

PURPLE, LAV, LAV2 = "70529F", "DCD6E8", "EEEBF4"
DARK, GREY, WHITE, MUTED, MUTED_BG = "333332", "6B6B6B", "FFFFFF", "B5B5B5", "F2F2F2"
YELLOW, TEAL, NAVY, RED = "FFB133", "2BC6BF", "284086", "F0503C"
HEAD, CODE = "DA_FuturaPT Medium", "Consolas"

prs = Presentation(SRC)
L = {l.name: l for l in prs.slide_layouts}
CONTENT, TWO = L["Header 1 Line Content 1 Row"], L["Header 1 Line Content 2 Blocks"]
SEC_Y, SEC_G, THANKS = L["Section + Number Yellow"], L["Section + Number Green"], L["Thank You Slide Yelloy"]

# The speakers' own photos and videos live in the deck. Shapes the generator places carry a stable name (the media key),
# so each run takes them from the input deck; media/ is only a fallback cache for a key the deck does not have yet.
MEDIA_DIR = os.path.join(WORK, "media"); os.makedirs(MEDIA_DIR, exist_ok=True)
P14 = "{http://schemas.microsoft.com/office/powerpoint/2010/main}media"
# The speakers' own recordings, by the slide they sit on.
VIDEO_ON_SLIDE = {"Home Management in action": "hub-demo",
                  "Blazor 11 - hidden tabs pause": "blazor-auto-pause",
                  "aspire run - the whole house on one machine": "aspire-run"}
DECK_MEDIA = {}
for _sl in prs.slides:
    for _sh in _sl.shapes:
        if _sh.shape_type == 13:
            DECK_MEDIA[_sh.name] = {"image": _sh.image.blob}
        elif _sh.shape_type == 16:
            _embed = _sh._element.find(".//" + P14).get(qn("r:embed"))
            _poster = _sh._element.find(".//" + qn("a:blip")).get(qn("r:embed"))
            DECK_MEDIA[_sh.name] = {"video": _sl.part.related_part(_embed).blob, "poster": _sl.part.related_part(_poster).blob}
            # a video the speaker inserted in PowerPoint keeps its file name, so also file it under the slide's own key
            _key = VIDEO_ON_SLIDE.get(_sl.shapes.title.text if _sl.shapes.title is not None else None)
            if _key and _key not in DECK_MEDIA:
                DECK_MEDIA[_key] = DECK_MEDIA[_sh.name]


def media_file(key, kind="image"):
    """A file for a media key: written from the input deck when it has the shape, else the cached copy."""
    path = os.path.join(MEDIA_DIR, key)
    shape_name = os.path.splitext(key)[0]
    if kind == "poster":
        shape_name = shape_name[:-len("-poster")]
    found = DECK_MEDIA.get(shape_name)
    if found is not None and kind in found:
        with open(path, "wb") as f:
            f.write(found[kind])
    if not os.path.exists(path):
        raise SystemExit(f"media {key!r} is neither in the input deck nor in {MEDIA_DIR}")
    return path


slide_num_xml = None
for sh in prs.slides[3].shapes:
    if sh.is_placeholder and sh.placeholder_format.idx == 4:
        slide_num_xml = copy.deepcopy(sh._element)

# Hand-made slides follow a map slide and run until the next section slide.
# They are kept as they are (content and notes) and put back after the regenerated map slide.
HAND_MADE_AFTER = ["05 - the heart of the house", "06 - agents join the house", "07 - the memory of the house"]
# Generated slides the author redesigned by hand: their version replaces the generated one.
KEEP_AS_IS = ["Broken migration: how to overcome it and how to protect against it"]
sld_ids = prs.slides._sldIdLst
hand_made = {}
current = None
for sld_el, sl in zip(list(sld_ids), list(prs.slides)):
    title = sl.shapes.title.text if sl.shapes.title is not None else None
    if title in KEEP_AS_IS:
        continue  # the author's own section slide sits inside its topic's group; it is kept separately
    if sl.slide_layout.name.startswith("Section") or sl.slide_layout.name.startswith("Thank"):
        current = None
    elif current is not None:
        hand_made[current].append(sld_el)
        continue
    if title in HAND_MADE_AFTER:
        current = title
        hand_made[title] = []
as_is = {}
for sld_el, sl in zip(list(sld_ids), list(prs.slides)):
    title = sl.shapes.title.text if sl.shapes.title is not None else None
    if title in KEEP_AS_IS:
        as_is[title] = sld_el
kept = {id(el) for els in hand_made.values() for el in els} | {id(el) for el in as_is.values()}
from pptx.opc.packuri import PackURI
for k, sld in enumerate([el for els in hand_made.values() for el in els] + list(as_is.values())):
    # new slides are named after the slide count, so move the kept ones out of the way
    prs.part.related_part(sld.rId).partname = PackURI(f"/ppt/slides/slide{1000 + k}.xml")
for sld in list(sld_ids)[2:]:
    if id(sld) in kept:
        sld_ids.remove(sld)  # keep the relationship, the slide comes back below
        continue
    prs.part.drop_rel(sld.rId)
    sld_ids.remove(sld)

def rgb(h): return RGBColor.from_string(h)

def fade(s):
    el = s._element
    old = el.find(qn("p:transition"))
    if old is not None: el.remove(old)
    tr = etree.fromstring('<p:transition xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" spd="slow"><p:fade/></p:transition>')
    el.find(qn("p:clrMapOvr")).addnext(tr)

def new_slide(layout, title=None, keep=(0,), notes=None):
    s = prs.slides.add_slide(layout)
    for ph in list(s.placeholders):
        if ph.placeholder_format.idx not in keep:
            ph._element.getparent().remove(ph._element)
    if title is not None:
        s.shapes.title.text = title
    if layout in (CONTENT, TWO) and slide_num_xml is not None:
        s.shapes._spTree.append(copy.deepcopy(slide_num_xml))
    if notes:
        s.notes_slide.notes_text_frame.text = notes
    return s

def set_run(r, size=None, color=None, bold=None, font=None, italic=None):
    if size: r.font.size = Pt(size)
    if color: r.font.color.rgb = rgb(color)
    if bold is not None: r.font.bold = bold
    if italic is not None: r.font.italic = italic
    if font: r.font.name = font

def tb(s, x, y, w, h, paras, size=24, color=DARK, bold=False, font=None, align=PP_ALIGN.LEFT,
       anchor=MSO_ANCHOR.TOP, margin=0, spacing=None, name=None):
    box = s.shapes.add_textbox(Inches(x), Inches(y), Inches(w), Inches(h))
    if name: box.name = name
    tf = box.text_frame; tf.word_wrap = True
    tf.margin_left = tf.margin_right = tf.margin_top = tf.margin_bottom = Inches(margin)
    tf.vertical_anchor = anchor
    if isinstance(paras, str): paras = [paras]
    for i, p in enumerate(paras):
        para = tf.paragraphs[0] if i == 0 else tf.add_paragraph()
        para.alignment = align
        if spacing: para.space_after = Pt(spacing)
        runs = [(p, {})] if isinstance(p, str) else p
        for text, o in runs:
            r = para.add_run(); r.text = text
            set_run(r, o.get("size", size), o.get("color", color), o.get("bold", bold), o.get("font", font), o.get("italic"))
    return box

def rect(s, x, y, w, h, fill, shape=MSO_SHAPE.RECTANGLE, line=None, radius=None, name=None):
    sp = s.shapes.add_shape(shape, Inches(x), Inches(y), Inches(w), Inches(h))
    if name: sp.name = name
    sp.fill.solid(); sp.fill.fore_color.rgb = rgb(fill)
    if line: sp.line.color.rgb = rgb(line); sp.line.width = Pt(2.5)
    else: sp.line.fill.background()
    sp.shadow.inherit = False
    if radius is not None and shape == MSO_SHAPE.ROUNDED_RECTANGLE:
        sp.adjustments[0] = radius
    sp.text_frame.text = ""
    return sp

def icon_png(cp, color="FFFFFF"):
    path = os.path.join(ICON_DIR, f"{cp}_{color}.png")
    if not os.path.exists(path):
        f = ImageFont.truetype("C:/Windows/Fonts/SegoeIcons.ttf", 400)
        im = Image.new("RGBA", (512, 512), (0, 0, 0, 0)); d = ImageDraw.Draw(im)
        ch = chr(int(cp, 16)); bb = d.textbbox((0, 0), ch, font=f)
        d.text(((512 - (bb[2] - bb[0])) / 2 - bb[0], (512 - (bb[3] - bb[1])) / 2 - bb[1]), ch, font=f,
               fill=tuple(int(color[i:i + 2], 16) for i in (0, 2, 4)) + (255,))
        im.save(path)
    return path

def icon(s, cp, x, y, d=1.1, bg=PURPLE, fg=WHITE):
    rect(s, x, y, d, d, bg, MSO_SHAPE.OVAL, name=f"Icon circle {cp}")
    pad = d * 0.24
    s.shapes.add_picture(icon_png(cp, fg), Inches(x + pad), Inches(y + pad), Inches(d - 2 * pad), Inches(d - 2 * pad))

def arrow(s, x1, y1, x2, y2, color=GREY, width=2.5, both=False, head=True, elbow=False):
    c = s.shapes.add_connector(MSO_CONNECTOR.ELBOW if elbow else MSO_CONNECTOR.STRAIGHT, Inches(x1), Inches(y1), Inches(x2), Inches(y2))
    c.line.color.rgb = rgb(color); c.line.width = Pt(width)
    ln = c.line._get_or_add_ln()
    if both: etree.SubElement(ln, qn("a:headEnd"), type="triangle")
    if head: etree.SubElement(ln, qn("a:tailEnd"), type="triangle")
    return c

# ---------- syntax highlighting ----------
KW = set("""abstract as async await base bool break case catch class const continue decimal default delegate do double else enum
event explicit extern false finally fixed float for foreach get set init goto if implicit in int interface internal is lock long
namespace new null object operator out override params private protected public readonly record ref return sealed short sizeof
stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using var virtual void
volatile while when union with not and or nameof required file scoped partial closed extension add remove""".split())
C_KW, C_TYPE, C_STR, C_COM, C_NUM, C_TXT = "AA0D91", "5C2699", "C41A16", "007400", "1C00CF", "242424"

def tokens_cs(line):
    out = []
    for m in re.finditer(r'(//.*$|#(?:if|else|endif|include|:\w+).*$)|(\$?@?"(?:[^"\\]|\\.)*")|(\b\d+(?:\.\d+)?\b)|([A-Za-z_][A-Za-z0-9_]*)|(\s+)|(.)', line):
        com, st, num, ident, ws, other = m.groups()
        if com: out.append((com, C_COM if com.startswith("//") else C_KW))
        elif st: out.append((st, C_STR))
        elif num: out.append((num, C_NUM))
        elif ident:
            if ident in KW: out.append((ident, C_KW))
            elif ident[0].isupper(): out.append((ident, C_TYPE))
            else: out.append((ident, C_TXT))
        else: out.append((ws or other, C_TXT))
    return out

_xml_open = False  # an attribute value continues on the next line

def tokens_xml(line):
    global _xml_open
    out = []
    if _xml_open:
        end = line.find('"')
        if end < 0:
            return [(line, C_STR)]
        out.append((line[:end + 1], C_STR))
        line = line[end + 1:]
        _xml_open = False
    for m in re.finditer(r'(<!--.*?-->)|(</?[\w.:]+)|([\w.:]+)(=)("[^"]*"|"[^"]*$)|(/?>)|(\s+)|([^<\s]+)', line):
        com, tag, an, eq, av, close, ws, txt = m.groups()
        if com: out.append((com, C_COM))
        elif tag: out.append((tag, C_KW))
        elif an:
            out += [(an, C_TYPE), (eq, C_TXT), (av, C_STR)]
            _xml_open = len(av) == 1 or not av.endswith('"')
        elif close: out.append((close, C_KW))
        else: out.append((ws or txt, C_TXT))
    return out

def tokens_sh(line):
    if line.lstrip().startswith("#"): return [(line, C_COM)]
    parts = line.split(" ", 1)
    return [(parts[0], C_KW)] + ([(" " + parts[1], C_TXT)] if len(parts) > 1 else [])

def tokens_plain(line): return [(line, C_TXT)]
LEX = {"cs": tokens_cs, "xml": tokens_xml, "sh": tokens_sh, "plain": tokens_plain}

def code(s, x, y, w, h, src, lang="cs", size=18, header=None, header_fill=PURPLE, fill=LAV, name=None):
    top = y
    if header:
        hb = rect(s, x, y, w, 0.62, header_fill, name=(name or "Code") + " header")
        tf = hb.text_frame; tf.margin_left = Inches(0.25); tf.vertical_anchor = MSO_ANCHOR.MIDDLE
        p = tf.paragraphs[0]; p.alignment = PP_ALIGN.LEFT
        r = p.add_run(); r.text = header; set_run(r, 20, WHITE, False, HEAD)
        top = y + 0.62
    body = rect(s, x, top, w, h - (top - y), fill, name=(name or "Code") + " body")
    tf = body.text_frame; tf.word_wrap = False
    tf.margin_left = tf.margin_right = Inches(0.25); tf.margin_top = tf.margin_bottom = Inches(0.18)
    tf.vertical_anchor = MSO_ANCHOR.TOP
    for i, line in enumerate(src.strip("\n").split("\n")):
        p = tf.paragraphs[0] if i == 0 else tf.add_paragraph()
        p.alignment = PP_ALIGN.LEFT
        toks = LEX[lang](line) if line else [(" ", C_TXT)]
        for text, col in toks or [(" ", C_TXT)]:
            r = p.add_run(); r.text = text; set_run(r, size, col, False, CODE)
    return body

def card(s, x, y, w, h, cp, title, body, bg=LAV2, icolor=PURPLE, tsize=26, bsize=20, d=1.0):
    rect(s, x, y, w, h, bg, name=f"Card {title}")
    icon(s, cp, x + 0.35, y + 0.35, d, icolor)
    tb(s, x + 0.35, y + 0.35 + d + 0.25, w - 0.7, 0.6, title, tsize, DARK, font=HEAD)
    tb(s, x + 0.35, y + 0.35 + d + 0.85, w - 0.7, h - d - 1.4, body, bsize, GREY)

def chip(s, x, y, w, text, fill=PURPLE, color=WHITE, size=20, h=0.6):
    c = rect(s, x, y, w, h, fill, MSO_SHAPE.ROUNDED_RECTANGLE, radius=0.5, name=f"Chip {text}")
    tf = c.text_frame; tf.margin_left = tf.margin_right = Inches(0.1); tf.vertical_anchor = MSO_ANCHOR.MIDDLE
    p = tf.paragraphs[0]; p.alignment = PP_ALIGN.CENTER
    r = p.add_run(); r.text = text; set_run(r, size, color, False, HEAD)
    return c

def icon_rows(s, x, y, w, rows, step=1.75, d=0.95, col=PURPLE, dsize=20):
    for i, (cp, t, d_) in enumerate(rows):
        yy = y + i * step
        icon(s, cp, x, yy + 0.1, d, col)
        tb(s, x + d + 0.3, yy + 0.05, w - d - 0.3, 0.55, t, 24, DARK, font=HEAD)
        tb(s, x + d + 0.3, yy + 0.65, w - d - 0.3, step - 0.7, d_, dsize, GREY)

SPEAKERS = {"01": "Vladislav Antonyuk", "02": "Vladislav Antonyuk", "03": "Vladislav Antonyuk", "04": "Vladislav Antonyuk",
            "05": "Rostyslav Skrypnyk", "06": "Rostyslav Skrypnyk", "07": "Andrey Tonkonog", "08": "Andrey Tonkonog"}


ROLES = {"Vladislav Antonyuk": "Technical Architect at DataArt, .NET Expert, Microsoft MVP, PhD",
         "Rostyslav Skrypnyk": "Team Lead at DataArt, Senior .NET Developer",
         "Andrey Tonkonog": ".NET Developer at DataArt"}


# share of the photo kept, and the face centre as a share of width and height
FACE_ZOOM = {"Rostyslav Skrypnyk": (0.55, 0.49, 0.44)}


def speaker_photo(name):
    """A round copy of speakers/<name>.jpg or .png, or None while there is no photo."""
    for ext in (".jpg", ".jpeg", ".png"):
        src = os.path.join(WORK, "speakers", name + ext)
        if os.path.exists(src):
            im = Image.open(src).convert("RGBA")
            side = min(im.size)
            # faces sit in the upper part of a portrait photo, so a tall picture is cut nearer its top
            top = (im.height - side) // 4
            box = ((im.width - side) // 2, top, (im.width + side) // 2, top + side)
            if name in FACE_ZOOM:  # a wide shot: cut a smaller square around the face
                zoom, fx, fy = FACE_ZOOM[name]
                half = side * zoom / 2
                box = (int(im.width * fx - half), int(im.height * fy - half), int(im.width * fx + half), int(im.height * fy + half))
            im = im.crop(box).resize((600, 600), Image.LANCZOS)
            mask = Image.new("L", (600, 600), 0)
            ImageDraw.Draw(mask).ellipse((0, 0, 599, 599), fill=255)
            im.putalpha(mask)
            out = os.path.join(ICON_DIR, "speaker-" + name.replace(" ", "-") + ".png")
            im.save(out)
            return out
    return None


def speaker(s, num):
    """The speaker of a topic, under the title of its section slide, with a round photo when there is one."""
    face = speaker_photo(SPEAKERS[num])
    tx = 4.46
    if face:
        pic = s.shapes.add_picture(face, Inches(4.46), Inches(7.85), Inches(1.5), Inches(1.5))
        pic.name = "Speaker photo"
        tx = 4.46 + 1.8
    box = s.shapes.add_textbox(Inches(tx), Inches(8.0), Inches(18.4 - tx), Inches(1.3))
    box.name = "Speaker"
    tf = box.text_frame; tf.word_wrap = True
    tf.margin_left = tf.margin_right = tf.margin_top = tf.margin_bottom = 0
    r = tf.paragraphs[0].add_run(); r.text = SPEAKERS[num]
    set_run(r, 32, DARK, False, HEAD)
    p = tf.add_paragraph(); p.space_before = Pt(6)
    r = p.add_run(); r.text = ROLES[SPEAKERS[num]]
    set_run(r, 20, DARK, False, None)


def section(layout, num, title, notes):
    s = new_slide(layout, title, keep=(0, 10), notes=notes)
    [p for p in s.placeholders if p.placeholder_format.idx == 10][0].text = num
    speaker(s, num)
    fade(s)
    return s

X0, XR, Y0 = 1.57, 18.42, 2.95
W = XR - X0
hw2 = (W - 0.3) / 2

# ---------- the Home Management map: reused as the transition into every topic ----------
ZONES = ["devices", "broker", "hub", "data", "clients", "ai", "dev"]

def home_map(s, hl, y=Y0, compact=False):
    """hl: set of zones to highlight; empty set = everything highlighted."""
    on = lambda z: not hl or z in hl
    def box(x, yy, w, h, z, fill):
        return rect(s, x, yy, w, h, fill if on(z) else MUTED_BG, line=(YELLOW if hl and z in hl else None), name=f"Zone {z}")
    def ic(cp, x, yy, d, z, col, fg=WHITE):
        icon(s, cp, x, yy, d, col if on(z) else MUTED, fg)
    def txt(x, yy, w, h, t, z, size=18, col=DARK, font=None, align=PP_ALIGN.LEFT, anchor=MSO_ANCHOR.TOP):
        tb(s, x, yy, w, h, t, size, col if on(z) else MUTED, font=font, align=align, anchor=anchor)
    h_main = 5.3
    # devices
    dx, dw = X0, 3.9
    txt(dx, y, dw, 0.45, "Devices", "devices", 20, PURPLE, HEAD)
    devs = [("E964", "ESP8266, ESP32-C6", "Arduino sensors, BLE"), ("E701", "Raspberry Pi Pico W", "nanoFramework fridge"), ("E950", "Orange Pi", ".NET 11 process device"),
            ("E722", "Cameras", "Frigate module")]
    for i, (cp, t, d) in enumerate(devs):
        yy = y + 0.55 + i * 1.2
        box(dx, yy, dw, 1.05, "devices", LAV2)
        ic(cp, dx + 0.15, yy + 0.15, 0.75, "devices", TEAL)
        txt(dx + 1.05, yy + 0.08, dw - 1.1, 0.45, t, "devices", 18, DARK, HEAD)
        txt(dx + 1.05, yy + 0.53, dw - 1.1, 0.45, d, "devices", 15, GREY)
    # broker
    bx, bw = dx + dw + 0.75, 2.6
    txt(bx, y, bw, 0.45, "Broker", "broker", 20, PURPLE, HEAD)
    box(bx, y + 0.55, bw, 4.65, "broker", TEAL)
    ic("E968", bx + (bw - 1.0) / 2, y + 1.3, 1.0, "broker", WHITE, TEAL if on("broker") else MUTED)
    for i, t in enumerate(["Mosquitto", "MQTT v5", "twin, status,", "telemetry,", "commands"]):
        tb(s, bx + 0.1, y + 2.55 + i * 0.45, bw - 0.2, 0.45, t, 18 if i < 2 else 16, WHITE if on("broker") else GREY,
           font=HEAD if i < 2 else None, align=PP_ALIGN.CENTER)
    # hub: one row per client, so every arrow lands on the hub itself
    hx, hw = bx + bw + 0.75, 4.6
    txt(hx, y, hw, 0.45, "Hub on .NET 11", "hub", 20, PURPLE, HEAD)
    box(hx, y + 0.55, hw, 4.65, "hub", PURPLE)
    for i, (cp, t) in enumerate([("E943", "REST API"), ("E80F", "Blazor UI"), ("E71B", "MCP server"), ("F22C", "Workflows, alerts")]):
        yy = y + 0.72 + i * 1.2
        icon(s, cp, hx + 0.25, yy, 0.7, WHITE if on("hub") else MUTED_BG, PURPLE if on("hub") else MUTED)
        tb(s, hx + 1.15, yy, hw - 1.3, 0.7, t, 19, WHITE if on("hub") else MUTED, anchor=MSO_ANCHOR.MIDDLE)
    # clients + ai
    cx = hx + hw + 0.75; cw = XR - cx
    txt(cx, y, cw, 0.45, "Clients", "clients", 20, PURPLE, HEAD)
    for i, (cp, t, z) in enumerate([("E8EA", ".NET MAUI app", "clients"), ("E774", "Blazor web", "clients"),
                                    ("E99A", "AI agents (MCP)", "ai"), ("E8BD", "Telegram, ntfy", "clients")]):
        yy = y + 0.55 + i * 1.2
        box(cx, yy, cw, 1.05, z, LAV2)
        ic(cp, cx + 0.15, yy + 0.15, 0.75, z, NAVY if z == "clients" else RED)
        txt(cx + 1.05, yy, cw - 1.1, 1.05, t, z, 18, DARK, HEAD, anchor=MSO_ANCHOR.MIDDLE)
    # bottom row: development under devices and broker, the database under the hub and clients
    by, bh = y + 5.6, 0.9
    box(X0, by, bx + bw - X0, bh, "dev", LAV)
    icon(s, "E943", X0 + 0.2, by + 0.1, 0.7, PURPLE if on("dev") else MUTED)
    txt(X0 + 1.1, by, bx + bw - X0 - 1.2, bh,
        [[("Development", {"font": HEAD})], [("Aspire, deploy scripts, tests, Claude Code", {})]],
        "dev", 16, DARK, anchor=MSO_ANCHOR.MIDDLE)
    box(hx, by, XR - hx, bh, "data", NAVY)
    icon(s, "E7B8", hx + 0.25, by + 0.1, 0.7, WHITE if on("data") else MUTED_BG, NAVY if on("data") else MUTED)
    tb(s, hx + 1.15, by, XR - hx - 1.3, bh, "EF Core 11 + SQLite: devices, workflows, history", 19,
       WHITE if on("data") else MUTED, anchor=MSO_ANCHOR.MIDDLE)
    # arrows
    for i in range(4):
        yy = y + 1.07 + i * 1.2
        arrow(s, dx + dw + 0.08, yy, bx - 0.08, yy, TEAL if on("devices") or on("broker") else MUTED, 2, both=True)
    for yy in (y + 1.07, y + 4.67):
        arrow(s, bx + bw + 0.08, yy, hx - 0.08, yy, TEAL if on("broker") or on("hub") else MUTED, 2, both=True)
    client_col = NAVY if on("clients") or on("ai") or on("hub") else MUTED
    for i in range(4):
        yy = y + 1.07 + i * 1.2
        # notifications only go out of the hub
        arrow(s, hx + hw + 0.08, yy, cx - 0.08, yy, client_col, 2, both=i < 3)
    data_col = NAVY if on("data") or on("hub") else MUTED
    arrow(s, hx + hw / 2, y + 5.2 + 0.06, hx + hw / 2, by - 0.06, data_col, 2, both=True)

def map_slide(title, hl, notes, caption=None):
    s = new_slide(CONTENT, title, notes=notes)
    home_map(s, set(hl))
    if caption:
        pass
    fade(s)
    return s

# =====================================================================
# 3. Home Management overview
s = new_slide(TWO, "Home Management", keep=(0, 10), notes=(
    "Наскрізна історія конференції - Home Management, мій домашній хаб на .NET 11. Усі сім доповідей сьогодні так чи інакше живуть у цьому проєкті: "
    "від прошивок у пристроях до мобільного застосунку, AI-агентів і навіть інструкцій для Claude Code, якими цей проєкт розробляється. "
    "Хаб працює на Orange Pi, пристрої говорять одним протоколом MQTT v5 через Mosquitto, а керувати будинком можна з вебу, MAUI-застосунку, Telegram або через AI-агента."))
ph = [p for p in s.placeholders if p.placeholder_format.idx == 10][0]
for i, it in enumerate(["Self-hosted smart home hub on an Orange Pi",
                        "Devices talk only to an MQTT v5 broker",
                        "Workflows combine devices: time, sun, values, status",
                        "Cameras via a Frigate module, alerts in Telegram",
                        "MCP server: AI agents run devices and workflows",
                        "Clients: Blazor web UI and a .NET MAUI app"]):
    p = ph.text_frame.paragraphs[0] if i == 0 else ph.text_frame.add_paragraph(); p.text = it
for i, t in enumerate(["ASP.NET Core 11", "Silverback", "EF Core 11", "MudBlazor", "MCP", "Aspire"]):
    chip(s, X0 + (i % 3) * 2.75, Y0 + 5.15 + (i // 3) * 0.85, 2.55, t, PURPLE, WHITE, 18, 0.62)
cw, chh = 3.9, 3.05
for i, (n, label, col) in enumerate([("1", "protocol for every device: MQTT v5", PURPLE), ("10+", "devices: ESP8266, ESP32, Raspberry Pi, cameras", TEAL),
                                     ("5", "client platforms, Linux included", NAVY), ("0", "cloud dependencies for the core", RED)]):
    cx = 10.23 + (i % 2) * (cw + 0.4); cy = Y0 + (i // 2) * (chh + 0.4)
    rect(s, cx, cy, cw, chh, LAV2, name=f"Stat {n}")
    tb(s, cx + 0.35, cy + 0.25, cw - 0.7, 1.5, n, 80, col, font=HEAD)
    tb(s, cx + 0.35, cy + 1.75, cw - 0.7, 1.1, label, 20, GREY)

# 4. The map
def questions(layout, num, topic):
    """Time for questions at the end of a topic, in the colors and with the number of its section."""
    s = new_slide(layout, "Questions: " + topic, keep=(0, 10))
    [p for p in s.placeholders if p.placeholder_format.idx == 10][0].text = num
    fade(s)
    return s


def photo(s, key, x, y, h, crop=(0, 0, 0, 0), w=None):
    """One of the speakers' photos, cropped (left, top, right, bottom); the width follows the cropped aspect unless given."""
    path = media_file(key)
    iw, ih = Image.open(path).size
    aspect = iw * (1 - crop[0] - crop[2]) / (ih * (1 - crop[1] - crop[3]))
    w = w or h * aspect
    pic = s.shapes.add_picture(path, Inches(x), Inches(y), Inches(w), Inches(h))
    pic.crop_left, pic.crop_top, pic.crop_right, pic.crop_bottom = crop
    pic.name = os.path.splitext(key)[0]
    return pic


def cropped_width(key, h, crop=(0, 0, 0, 0)):
    iw, ih = Image.open(media_file(key)).size
    return h * iw * (1 - crop[0] - crop[2]) / (ih * (1 - crop[1] - crop[3]))


def movie(s, key, x, y, w, h):
    """One of the speakers' recordings with its poster frame."""
    poster = os.path.splitext(key)[0] + "-poster.png"
    m = s.shapes.add_movie(media_file(key, "video"), Inches(x), Inches(y), Inches(w), Inches(h),
                           poster_frame_image=media_file(poster, "poster"), mime_type="video/mp4")
    m.name = os.path.splitext(key)[0]
    return m


def caption(s, x, y, w, title, text):
    """A dark band with a short caption, laid over the bottom of a photo."""
    rect(s, x, y, w, 0.95, DARK, name=f"Caption {title}")
    tb(s, x + 0.25, y + 0.08, w - 0.5, 0.42, title, 18, WHITE, font=HEAD)
    tb(s, x + 0.25, y + 0.5, w - 0.5, 0.4, text, 14, WHITE)


def video_placeholder(s, caption):
    """A dashed 16:9 frame the speaker replaces with a recorded video."""
    vh = 6.85; vw = vh * 16 / 9; vx = X0 + (W - vw) / 2
    frame = rect(s, vx, Y0, vw, vh, MUTED_BG, name="Video placeholder")
    frame.line.color.rgb = rgb(GREY); frame.line.width = Pt(2)
    from pptx.enum.dml import MSO_LINE_DASH_STYLE
    frame.line.dash_style = MSO_LINE_DASH_STYLE.DASH
    icon(s, "E714", vx + vw / 2 - 0.6, Y0 + vh / 2 - 1.1, 1.2, GREY)
    tb(s, vx, Y0 + vh / 2 + 0.3, vw, 0.6, caption, 22, GREY, align=PP_ALIGN.CENTER)


s = new_slide(CONTENT, "Home Management in action", notes="")
# the speaker's recording of the live hub on the content grid (2792 x 1812), and the two boards in a column on the right
demo = movie(s, "hub-demo.mp4", X0, Y0, 6.85 * 2792 / 1812, 6.85)
cx = Emu(demo.left + demo.width).inches + 0.4; cw = XR - cx
OPI_CROP = (0.0526, 0.4150, 0, 0)
oh = cw / cropped_width("orange-pi-5-pro.jpg", 1, OPI_CROP)
photo(s, "orange-pi-5-pro.jpg", cx, Y0, oh, OPI_CROP)
tb(s, cx, Y0 + oh + 0.05, cw, 0.4, "Orange Pi 5 Pro: the hub, Frigate, the NPU", 15, DARK, font=HEAD, align=PP_ALIGN.CENTER)
eh = 6.85 - oh - 0.5 - 0.45
ew = cropped_width("esp32-c6.png", eh)
photo(s, "esp32-c6.png", cx + (cw - ew) / 2, Y0 + oh + 0.5, eh)
tb(s, cx, Y0 + 6.85 - 0.4, cw, 0.4, "ESP32-C6: the Bluetti bridge", 15, DARK, font=HEAD, align=PP_ALIGN.CENTER)

map_slide("The house we will walk through", [], "")

# 5. Agenda
s = new_slide(CONTENT, "Today at .NET Conf 2026 Ukraine", notes=(
    "Сім тем, і кожна - це шматок того самого будинку. Почнемо з платформи (.NET 11), потім спустимося до заліза, піднімемося до застосунку на всіх платформах, "
    "зберемо власний IoT-хаб на MQTT v5, додамо AI, поговоримо про міграції бази, які ламаються, і завершимо тим, як влаштувати інструкції для Claude Code, що допомагає це все писати."))
agenda = [("01", "What's new in .NET 11", "The platform under the whole house", "E80F", "hub"),
          ("02", "Bringing C# to embedded devices", ".NET IoT, GPIO, nanoFramework", "E950", "devices"),
          ("03", ".NET MAUI Everywhere", "One app: phone, desktop, Linux", "E8EA", "clients"),
          ("04", "Aspire 17", "The whole house on one machine", "E9F5", "dev"),
          ("05", "Building Your Own IoT Hub with MQTT v5 and .NET", "Broker, twins, telemetry, commands", "E968", "broker"),
          ("06", "Bringing AI to the Smart Home", "MCP tools and agents", "E99A", "ai"),
          ("07", "Broken migration: how to overcome it and how to protect against it", "A night release, step by step", "E7B8", "data"),
          ("08", "Finding the ideal architecture for Claude Code instructions", "How this project is built", "E943", "dev")]
aw = (W - 0.4) / 2
for i, (n, t, d, cp, z) in enumerate(agenda):
    col_i, row_i = (0, i) if i < 4 else (1, i - 4)
    xx = X0 + col_i * (aw + 0.4); yy = Y0 + row_i * 1.72
    rect(s, xx, yy, aw, 1.55, LAV2, name=f"Agenda {n}")
    tb(s, xx + 0.3, yy, 1.2, 1.55, n, 44, YELLOW if i % 2 == 0 else TEAL, font=HEAD, anchor=MSO_ANCHOR.MIDDLE)
    tb(s, xx + 1.55, yy + 0.1, aw - 2.9, 0.95, t, 20, DARK, font=HEAD, anchor=MSO_ANCHOR.MIDDLE)
    tb(s, xx + 1.55, yy + 1.05, aw - 2.9, 0.4, d, 16, GREY)
    icon(s, cp, xx + aw - 1.2, yy + 0.32, 0.9, PURPLE)

# =====================================================================
# 01 .NET 11
section(SEC_Y, "01", "What's new in .NET 11", "")
map_slide("01 - .NET 11 runs the whole house", ["hub", "data", "devices"], "")

s = new_slide(CONTENT, ".NET 11 at a glance", notes="")
tiles = [("E9F5", "Runtime", "Runtime Async: the runtime suspends async methods", "Hub, DeviceSdk, devices"),
         ("E7B8", "Libraries", "Process API, LeftJoin, async validation", "Process device"),
         ("EA86", "C# 15", "union, closed, with(...), extension indexers", "Results, triggers"),
         ("E774", "ASP.NET Core 11", "OpenAPI 3.2, MCP server template", "REST API, MCP"),
         ("E80F", "Blazor 11", "Auto pause of hidden tabs, [PersistentState]", "Devices page"),
         ("E8F1", "EF Core 11", "Complex types, leaner SQL, vectors", "SQLite store")]
tw3, th3 = (W - 2 * 0.35) / 3, 3.25
for i, (cp, t, d, used) in enumerate(tiles):
    xx = X0 + (i % 3) * (tw3 + 0.35); yy = Y0 + (i // 3) * (th3 + 0.35)
    rect(s, xx, yy, tw3, th3, LAV2, name=f"Tile {t}")
    icon(s, cp, xx + 0.3, yy + 0.3, 0.85, PURPLE)
    tb(s, xx + 1.4, yy + 0.4, tw3 - 1.7, 0.7, t, 24, DARK, font=HEAD, anchor=MSO_ANCHOR.MIDDLE)
    tb(s, xx + 0.3, yy + 1.35, tw3 - 0.6, 1.0, d, 19, GREY)
    chip(s, xx + 0.3, yy + th3 - 0.8, tw3 - 0.6, used, YELLOW, DARK, 17, 0.55)

s = new_slide(CONTENT, "Runtime Async - what changes", notes="")
code(s, X0, Y0, hw2, 2.45, """
async Task<double> GetTemperatureAsync(CancellationToken ct)
{
    var json = await device.ReadAsync("status", ct);
    return Parse(json);
}""", "cs", 17, header="You write", name="Async you write")
code(s, X0, Y0 + 2.7, hw2, 4.15, """
// generated by the compiler (simplified)
struct <GetTemperatureAsync>d__0 : IAsyncStateMachine
{
    public int <>1__state;          // where to continue
    public AsyncTaskMethodBuilder<double> <>t__builder;
    private TaskAwaiter<string> <>u__1;

    void IAsyncStateMachine.MoveNext()
    {
        switch (<>1__state) { /* code before and after await */ }
    }
}""", "cs", 16, header="Until .NET 10: the compiler rewrites it", header_fill=GREY, fill=MUTED_BG, name="Async before")
rx = X0 + hw2 + 0.3
rect(s, rx, Y0, hw2, 0.62, PURPLE, name="Async after header")
tb(s, rx + 0.25, Y0, hw2 - 0.5, 0.62, ".NET 11: the runtime does it", 20, WHITE, font=HEAD, anchor=MSO_ANCHOR.MIDDLE)
rect(s, rx, Y0 + 0.62, hw2, 3.2, LAV2, name="Async after body")
tb(s, rx + 0.35, Y0 + 0.9, hw2 - 0.7, 2.8, [
    [("-  ", {"color": PURPLE}), ("The method is compiled as written, no hidden struct", {})],
    [("-  ", {"color": PURPLE}), ("At await, CoreCLR saves the frame and returns", {})],
    [("-  ", {"color": PURPLE}), ("When the result is ready, CoreCLR resumes it", {})],
    [("-  ", {"color": PURPLE}), ("The source code does not change", {})]], 24, DARK, spacing=14)
code(s, rx, Y0 + 4.1, hw2, 2.75, """
<PropertyGroup>
  <TargetFramework>net11.0</TargetFramework>
  <Features>$(Features);runtime-async=on</Features>
</PropertyGroup>""", "xml", 18, header="One line per project: HomeManagement.csproj", name="Async csproj")

s = new_slide(CONTENT, "Runtime Async - measured", notes="")
code(s, X0, Y0, 10.0, 6.85, """
[MemoryDiagnoser, Config(typeof(RuntimeAsyncConfig))]
public class AsyncBenchmarks
{
    // 3 nested awaits wait for a reply, like the hub waits for a device
    [Benchmark] public Task Suspending()
    {
        var reply = new TaskCompletionSource();
        var call = OuterAsync(reply.Task);  // all three methods suspend here
        reply.SetResult();                  // the reply arrives, they resume
        return call;
    }
    // the same chain when the result is already there
    [Benchmark] public Task Completed() => OuterCompletedAsync();
    static async Task OuterAsync(Task reply) => await MiddleAsync(reply);
    static async Task MiddleAsync(Task reply) => await InnerAsync(reply);
    static async Task InnerAsync(Task reply) => await reply;
    static async Task<int> OuterCompletedAsync() => await MiddleCompletedAsync() + 1;
    static async Task<int> MiddleCompletedAsync() => await InnerCompletedAsync() + 1;
    static async Task<int> InnerCompletedAsync() => await Task.FromResult(1);
}
// .NET 10, then the same code on .NET 11 built twice
class RuntimeAsyncConfig : ManualConfig
{
    public RuntimeAsyncConfig()
    {
        AddJob(Job.Default.WithRuntime(CoreRuntime.Core10_0).WithId(".NET 10").AsBaseline());
        AddJob(Job.Default.WithRuntime(CoreRuntime.Core11_0).WithId(".NET 11 compiler async"));
        AddJob(Job.Default.WithRuntime(CoreRuntime.Core11_0).WithId(".NET 11 runtime async")
            .WithArguments([new MsBuildArgument("/p:Features=runtime-async=on")]));
    }
}""", "cs", 11.5, header="BenchmarkDotNet: AsyncBenchmarks.cs", name="Bench code")
rx = X0 + 10.3; rw = XR - rx
rows = [("Method", "Job", "Mean", "Allocated"),
        ("Suspending", ".NET 10", "135.0 ns", "376 B"),
        ("Suspending", ".NET 11 compiler async", "125.8 ns", "376 B"),
        ("Suspending", ".NET 11 runtime async", "84.5 ns", "376 B"),
        ("Completed", ".NET 10", "13.0 ns", "0 B"),
        ("Completed", ".NET 11 compiler async", "12.5 ns", "0 B"),
        ("Completed", ".NET 11 runtime async", "5.6 ns", "0 B")]
tbl = s.shapes.add_table(len(rows), 4, Inches(rx), Inches(Y0), Inches(rw), Inches(0.55 * len(rows))).table
for ci, wv in enumerate((1.4, 2.65, 1.3, rw - 5.35)): tbl.columns[ci].width = Inches(wv)
for ri, row in enumerate(rows):
    tbl.rows[ri].height = Inches(0.55)
    for ci, val in enumerate(row):
        cell = tbl.cell(ri, ci); cell.fill.solid()
        runtime = ri in (3, 6)
        cell.fill.fore_color.rgb = rgb(PURPLE if ri == 0 else (LAV if runtime else LAV2))
        cell.margin_left = Inches(0.12); cell.vertical_anchor = MSO_ANCHOR.MIDDLE
        p = cell.text_frame.paragraphs[0]; p.text = ""
        r = p.add_run(); r.text = val
        set_run(r, 14, WHITE if ri == 0 else (PURPLE if runtime and ci >= 2 else DARK), False, HEAD if ri == 0 or (runtime and ci >= 2) else None)
cw3 = (rw - 0.4) / 3
for k, (big, small) in enumerate([("1.6x", "faster than .NET 10 when it suspends"), ("2.3x", "faster than .NET 10 when already done"), ("56 B", "per waiting method, not 104 B, + 128 B once")]):
    xx = rx + k * (cw3 + 0.2)
    rect(s, xx, Y0 + 4.0, cw3, 1.6, LAV2, name=f"Gain {k}")
    tb(s, xx, Y0 + 4.05, cw3, 0.8, big, 36, PURPLE, font=HEAD, align=PP_ALIGN.CENTER)
    tb(s, xx + 0.12, Y0 + 4.85, cw3 - 0.24, 0.7, small, 13, DARK, align=PP_ALIGN.CENTER)
# memory by chain depth: the two lines cross at three methods
depth = [("Waiting methods", "1", "3", "6"), ("Compiler async", "191 B", "376 B", "688 B"), ("Runtime async", "272 B", "384 B", "552 B")]
dt = s.shapes.add_table(3, 4, Inches(rx), Inches(Y0 + 5.75), Inches(rw), Inches(0.36 * 3)).table
for ci, wv in enumerate((2.35, (rw - 2.35) / 3, (rw - 2.35) / 3, (rw - 2.35) / 3)): dt.columns[ci].width = Inches(wv)
for ri, row in enumerate(depth):
    dt.rows[ri].height = Inches(0.36)
    for ci, val in enumerate(row):
        cell = dt.cell(ri, ci); cell.fill.solid()
        cell.fill.fore_color.rgb = rgb(PURPLE if ri == 0 else (LAV if ri == 2 else LAV2))
        cell.margin_left = Inches(0.12); cell.margin_top = cell.margin_bottom = Inches(0.02); cell.vertical_anchor = MSO_ANCHOR.MIDDLE
        p = cell.text_frame.paragraphs[0]; p.text = ""
        r = p.add_run(); r.text = val
        set_run(r, 12, WHITE if ri == 0 else (PURPLE if ri == 2 and ci > 0 else DARK), False, HEAD if ri == 0 or (ri == 2 and ci > 0) else None)
tb(s, X0 + 10.3, Y0 + 6.9, XR - X0 - 11.5, 0.4, "BenchmarkDotNet 0.16, .NET 10.0.16 / 11.0.1, 3 launches. Depth: recursive chain.", 10, GREY)

s = new_slide(CONTENT, "Process API - hub and camera agent", notes="")
code(s, X0, Y0, hw2, 5.45, """
var process = new Process
{
    StartInfo = new ProcessStartInfo(fileName, arguments)
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true
    }
};
var output = new StringBuilder();
var error = new StringBuilder();
process.OutputDataReceived += (_, e) => output.AppendLine(e.Data);
process.ErrorDataReceived += (_, e) => error.AppendLine(e.Data);

process.Start();
process.BeginOutputReadLine();  // read both pipes, or a full one hangs
process.BeginErrorReadLine();
await process.WaitForExitAsync(timeout.Token);  // keeps running on timeout

var ok = process.ExitCode == 0;
return (ok, (ok ? output : error).ToString().Trim());

Process.Start("reboot");  // the Process is never disposed""", "cs", 12, header="Before .NET 11: the safe way with events (sketch)", header_fill=GREY, fill=MUTED_BG, name="Process before")
code(s, X0 + hw2 + 0.3, Y0, hw2, 5.45, """
var startInfo = new ProcessStartInfo(fileName, arguments)
{
    RedirectStandardOutput = true,
    RedirectStandardError = true
};

var result = await Process.RunAndCaptureTextAsync(
    startInfo, timeout.Token);

var output = result.ExitStatus.ExitCode == 0
    ? result.StandardOutput
    : result.StandardError;
return (result.ExitStatus.ExitCode == 0, output.Trim());

Process.StartAndForget("reboot");""", "cs", 14, header=".NET 11: Home.razor.cs in the hub, e.g. uptime -p", name="Process after")
for i, (t, d) in enumerate([("RunAndCaptureTextAsync", "Reads stdout and stderr at the same time, waits for the exit. Cancelling kills the process and throws."),
                            ("StartAndForget", "Starts the process, releases its handle at once and returns the process id. For reboot and poweroff.")]):
    xx = X0 + i * (hw2 + 0.3)
    rect(s, xx, Y0 + 5.65, hw2, 1.2, LAV2, name=f"Process api {t}")
    tb(s, xx + 0.3, Y0 + 5.7, hw2 - 0.6, 0.45, t, 18, PURPLE, font=CODE)
    tb(s, xx + 0.3, Y0 + 6.12, hw2 - 0.6, 0.7, d, 15, DARK)

s = new_slide(CONTENT, "C# 15 at a glance", notes=(
    "C# 15 - мова за замовчуванням для net11.0. Коротко про кожну можливість. with(...) у колекційному виразі передає ємність або компаратор: наприклад, множина id пристроїв без урахування регістру. "
    "union - розмічені об'єднання з вичерпним switch. closed - закрита ієрархія класів, від якої не можна успадкуватися поза збіркою. Індексатори розширення, і мітки для break та continue у вкладених циклах. "
    "Union і closed детально розберемо на моделі workflows хаба."))
code(s, X0, Y0, 11.0, 6.85, """
// collection expression arguments
HashSet<string> deviceIds = [with(StringComparer.OrdinalIgnoreCase), .. ids];

// union types
public union StepOutcome(StepSucceeded, StepFailed);

// closed hierarchies
public closed class WorkflowTrigger { public int Id { get; init; } }

// extension indexers: devices["second-floor-door-lamp"]
extension(IEnumerable<Device> devices)
{
    public Device? this[string id] =>
        devices.FirstOrDefault(d => d.DeviceId == id);
}

// labeled break / continue
devices: foreach (var device in all)
    foreach (var action in device.Actions)
        if (action.IsObsolete) continue devices;""", "cs", 16, header="C# 15 in Home Management terms", name="CS15 glance")
icon_rows(s, X0 + 11.4, Y0, XR - X0 - 11.4, [
    ("F0E2", "with(...)", "Capacity or comparer inside [ ]"),
    ("EA86", "union", "One of a fixed set of types"),
    ("E83D", "closed", "No subtypes outside the assembly"),
    ("E8F1", "Extension indexers", "this[...] in extension blocks")], step=1.75, d=0.9)

s = new_slide(CONTENT, "Unions - the problem", notes="")
code(s, X0, Y0, 10.4, 5.0, """
// one record for every outcome
public record DeviceActionExecutionResult(bool IsSuccess, string Message);

// the pump is switched off
return new DeviceActionExecutionResult(false, "'Pump' is offline.");

// the pump answered, but with an error
return new DeviceActionExecutionResult(false, response.Output);

// DeviceService.cs: here both look the same
return result.IsSuccess
    ? OperationResult.Success(result.Message)    // 200
    : OperationResult.Failure(result.Message);   // 502 for both""", "cs", 16, header="Before: one record for every outcome (shortened)", header_fill=GREY, fill=MUTED_BG, name="Problem code")
rx = X0 + 10.8; rw = XR - rx
for i, (t, d, col) in enumerate([("The pump is offline", "false + text  \u2192  502", RED),
                                  ("The pump answered with an error", "false + text  \u2192  502", RED),
                                  ("A new reason, e.g. a timeout", "one more text, nobody notices", GREY)]):
    yy = Y0 + i * 1.7
    rect(s, rx, yy, rw, 1.45, LAV2, name=f"Problem {i}")
    tb(s, rx + 0.3, yy + 0.15, rw - 0.6, 0.55, t, 20, DARK, font=HEAD)
    tb(s, rx + 0.3, yy + 0.75, rw - 0.6, 0.55, d, 19, col, font=CODE)
rect(s, X0, Y0 + 5.3, W, 1.55, LAV, name="Problem summary")
tb(s, X0 + 0.4, Y0 + 5.3, W - 0.8, 1.55, [[("The reason lives only in the text. ", {"font": HEAD, "color": PURPLE}),
   ("The API cannot tell a switched-off device from a broken one, and the compiler cannot help.", {})]], 22, DARK, anchor=MSO_ANCHOR.MIDDLE)

s = new_slide(CONTENT, "Unions - one type per outcome", notes="")
code(s, X0, Y0, W, 3.95, """
// each outcome is its own small type with only its own data
public sealed record class ActionSucceeded(string Action, string? Output);
public sealed record class ActionDeviceOffline(string DeviceName);
public sealed record class ActionValueMissing(string DeviceName, string Action, bool IsEvent);
public sealed record class ActionFailed(string? Output);
public union DeviceActionResult(ActionSucceeded, ActionDeviceOffline, ActionValueMissing, ActionFailed);

public async Task<DeviceActionResult> ExecuteAsync(Device device, DeviceAction action, ...)
{
    if (!stateStore.IsOnline(device.DeviceId))
        return new ActionDeviceOffline(device.Name);   // the method returns DeviceActionResult:
                                                       // the record converts to the union by itself""", "cs", 15,
     header="DeviceManagement / DeviceActionExecutor.cs", name="Union decl")
lw_ = 10.2; rx = X0 + lw_ + 0.3; rw = XR - rx
code(s, X0, Y0 + 4.15, lw_, 2.7, """
return result switch
{
    ActionSucceeded => OperationResult.Success(result.Message),         // 200
    ActionDeviceOffline or ActionValueMissing
        => OperationResult.Unavailable(result.Message),                 // 503
    ActionFailed => OperationResult.Failure(result.Message)             // 502
};""", "cs", 15, header="DeviceService.cs: one HTTP status per reason, no default arm", name="Union switch")
code(s, rx, Y0 + 4.15, rw, 2.7, """
public union DeviceActionResult(..., ActionTimedOut);

warning CS8509: The switch expression does
not handle all possible values of its input
type (it is not exhaustive). For example,
the pattern 'ActionTimedOut' is not covered.""", "plain", 13, header="Add a case: dotnet build", header_fill=NAVY, fill=MUTED_BG, name="Union warning")

s = new_slide(CONTENT, "C# 15 - closed hierarchies", notes="")
code(s, X0, Y0, hw2, 5.95, """
// every trigger type in one row, 20 nullable columns
public class WorkflowTriggerCondition
{
    public WorkflowTriggerType TriggerType { get; set; }
    public DateOnly? TriggerDate { get; set; }
    public TimeOnly? TriggerTime { get; set; }
    public DeviceAction? TriggerSourceAction { get; set; }
    public DeviceStatus? TriggerDeviceStatus { get; set; }
    ...
}

return condition.TriggerType switch
{
    WorkflowTriggerType.Date => EvaluateDateCondition(...),
    ...
    _ => new ConditionEvaluationResult(false, null)
};""", "cs", 15, header="Before: one row for every type", header_fill=GREY, fill=MUTED_BG, name="Closed before")
code(s, X0 + hw2 + 0.3, Y0, hw2, 5.95, """
// EF Core stores the type in TriggerType (TPH)
public closed class WorkflowTrigger { ... }

public sealed class DateTrigger : WorkflowTrigger
{
    public DateOnly Date { get; set; }
}
...

return trigger switch   // no '_' arm, no CS8509
{
    DateTrigger date => EvaluateDate(date, tick.LocalNow),
    TimeTrigger time => EvaluateTime(time, tick),
    DeviceResultTrigger deviceResult => await ...,
    DeviceStatusTrigger deviceStatus => ...
};""", "cs", 15, header="Now: a closed family", name="Closed after")
tb(s, X0, Y0 + 6.2, W, 0.6, [[("union", {"font": CODE, "color": PURPLE}), ("  combines existing types      ", {}),
                              ("closed", {"font": CODE, "color": TEAL}), ("  a family you own, with a shared base", {})]], 20, DARK)

s = new_slide(CONTENT, "Blazor 11 - hidden tabs pause", notes="")
# the speaker's own recording, at the size and place they chose
vw = 10.432
movie(s, "blazor-auto-pause.mp4", X0, Y0, vw, 6.722)
rx = X0 + vw + 0.35; rw = XR - rx
code(s, rx, Y0, rw, 2.2, """
app.MapRazorComponents<App>()
  .AddInteractiveServerRenderMode()
  .WithBrowserOptions(options =>
      options.AddAutoPause());""", "cs", 15, header="Program.cs", name="Pause program")
code(s, rx, Y0 + 2.45, rw, 1.75, """
[PersistentState]
public HashSet<int>? ExpandedDevices
    { get; set; }""", "cs", 15, header="Devices.razor.cs", name="Pause state")
tb(s, rx, Y0 + 4.45, rw, 2.45, [
    [("Before  ", {"font": HEAD, "color": GREY}), ("a hidden tab kept its circuit in server memory", {})],
    [("Now  ", {"font": HEAD, "color": PURPLE}), ("after 2 min hidden the circuit is paused and freed", {})],
    [("Back  ", {"font": HEAD, "color": TEAL}), ("a new circuit; only [PersistentState] survives", {})]], 19, DARK, spacing=10)

s = new_slide(CONTENT, "ASP.NET Core 11 in the hub", notes="")
cards = [("Union types over HTTP", "public union DeviceActionResult(...);", "Unions in JSON bodies, anyOf in OpenAPI", "Next: return the union as is", NAVY),
         ("Async validation", "builder.Services.AddValidation();", "Async attributes and models; EditForm awaits them", "Idea: unique device names", NAVY),
         ("[ShortCircuit]", 'app.MapGet("/health",\n    [ShortCircuit] () => "Healthy");', "Skips the rest of the middleware after routing", "Not used yet", GREY),
         ("OpenAPI 3.2 by default", 'app.MapMethods("/search",\n    ["QUERY"], ...);', "HTTP QUERY, binary file schemas", "Not used yet", GREY),
         ("Zstandard compression", "services.AddResponseCompression();\napp.UseResponseCompression();", "With the middleware, zstd is chosen before br and gzip", "Not used yet", GREY),
         ("MCP server template", "dotnet new mcpserver -o MyMcpServer", "Now in the SDK; the hub uses the same package", "In the hub: /mcp", PURPLE)]
ch = 3.25
for i, (t, src, d, tag, col) in enumerate(cards):
    xx = X0 + (i % 3) * (tw3 + 0.35); yy = Y0 + (i // 3) * (ch + 0.35)
    rect(s, xx, yy, tw3, ch, LAV2, name=f"Aspnet card {t}")
    rect(s, xx, yy, tw3, 0.12, col, name=f"Aspnet bar {t}")
    tb(s, xx + 0.3, yy + 0.3, tw3 - 0.6, 0.55, t, 25, DARK, font=HEAD)
    rect(s, xx + 0.3, yy + 0.95, tw3 - 0.6, 0.85, WHITE, name=f"Aspnet code {t}")
    tb(s, xx + 0.45, yy + 0.95, tw3 - 0.9, 0.85, src.split("\n"), 15, PURPLE, font=CODE, anchor=MSO_ANCHOR.MIDDLE)
    tb(s, xx + 0.3, yy + 1.9, tw3 - 0.6, 0.75, d, 17, GREY)
    chip(s, xx + 0.3, yy + ch - 0.7, tw3 - 0.6, tag, col, WHITE, 16, 0.5)

s = new_slide(CONTENT, "LINQ and EF Core 11", notes=(
    "LINQ нарешті має LeftJoin, RightJoin і FullJoin для IEnumerable, IQueryable та IAsyncEnumerable. Без селектора вони повертають кортеж, який деконструюється прямо у foreach. "
    "Приклад для хаба: список усіх пристроїв з останньою телеметрією, навіть якщо пристрій ще нічого не надіслав. EF Core 11 транслює це в SQL JOIN, генерує чистіший SQL без зайвих JOIN і CAST, а комплексні типи працюють усюди. "
    "Наш хаб зберігає все в SQLite через EF Core, і саме міграціям цієї бази буде присвячена шоста доповідь."))
code(s, X0, Y0, 11.0, 6.85, """
// every device, with or without telemetry
var rows = await db.Devices
    .LeftJoin(db.Telemetry,
        d => d.DeviceId,
        t => t.DeviceId)
    .ToListAsync(token);

foreach (var (device, telemetry) in rows)
{
    Console.WriteLine(
        $"{device.Name}: {telemetry?.Payload ?? "no data yet"}");
}

// whole entity with the max value, computed in SQL
var busiest = await db.Devices.MaxByAsync(d => d.Actions.Count, token);""", "cs", 17, header="Sketch for the hub: LeftJoin + MaxByAsync", name="Linq sample")
icon_rows(s, X0 + 11.4, Y0, XR - X0 - 11.4, [
    ("E8F1", "LeftJoin / FullJoin", "FullJoin becomes SQL FULL JOIN"),
    ("E9F9", "MaxBy / MinBy", "Translated to SQL, one row back"),
    ("E7B8", "Leaner SQL", "Fewer JOINs, no no-op CASTs"),
    ("F0E2", "SQLite", "Ordered string.Join: group_concat ORDER BY")], step=1.75, d=0.9, dsize=19)

s = new_slide(CONTENT, "EF Core 11 - complex types and migrations", notes="")
code(s, X0 + hw2 + 0.3, Y0, hw2, 3.45, """
// the same mapping, no ComplexProperty block
builder.Property(x => x.From.Reference).HasColumnName("FromReference");
builder.Property(x => x.From.FixedTime).HasColumnName("FromTime");
builder.Property(x => x.From.OffsetMinutes)
    .HasColumnName("FromOffsetMinutes");
builder.Property(x => x.To!.Reference).HasColumnName("ToReference");
// ... ToTime, ToOffsetMinutes""", "cs", 13, header="EF Core 11: WorkflowConfiguration.cs now", name="Complex now")
code(s, X0, Y0, hw2, 3.45, """
// TimePoint is a complex type: three columns, no table
builder.ComplexProperty(x => x.From, from =>
{
    from.Property(x => x.Reference).HasColumnName("FromReference");
    from.Property(x => x.FixedTime).HasColumnName("FromTime");
    from.Property(x => x.OffsetMinutes)
        .HasColumnName("FromOffsetMinutes");
});
// ... and the same block for To""", "cs", 13, header="Before EF Core 11: a block per complex property", header_fill=GREY, fill=MUTED_BG, name="Complex before")
code(s, X0, Y0 + 3.75, hw2, 3.1, """
partial class HomeManagementDbContextModelSnapshot : ModelSnapshot
{
    // If you encounter a merge conflict in the line below, it means you
    // need to discard one of the migration branches and recreate its
    // migrations on top of the other branch.
    public override string LastMigrationId =>
        "20261125090753_DashboardWidgetProperties";""", "cs", 13, header="New in the generated snapshot", name="Ef snapshot code")
code(s, X0 + hw2 + 0.3, Y0 + 3.75, hw2, 3.1, """
# create and apply a migration in one step
dotnet ef database update AddDeviceHistory --add

# defaults for every dotnet ef command
.config/dotnet-ef.json""", "sh", 15, header="Migrations tooling", name="Ef migrations")

# =====================================================================
# 02 Embedded
PIN_GOLD = "C9A227"


def board(s, x, y, w, h, title, color, pins, side="right", text_color=WHITE, sub=None):
    """A module drawn as a colored board with labeled pins on one side. Returns the pin centers by label."""
    rect(s, x, y, w, h, color, MSO_SHAPE.ROUNDED_RECTANGLE, radius=0.06, name=f"Board {title}")
    tb(s, x + 0.2, y + 0.15, w - 0.4, 0.5, title, 18, text_color, font=HEAD, align=PP_ALIGN.CENTER)
    if sub:
        tb(s, x + 0.2, y + 0.6, w - 0.4, 0.4, sub, 13, text_color, align=PP_ALIGN.CENTER)
    centers = {}
    top = y + 1.15; step = (h - 1.35) / max(len(pins), 1)
    for i, (label, hl) in enumerate(pins):
        cy = top + i * step + step / 2
        px = x + w - 0.3 if side == "right" else x + 0.3
        d = 0.24
        rect(s, px - d / 2, cy - d / 2, d, d, hl or PIN_GOLD, MSO_SHAPE.OVAL, name=f"Pin {title} {label}")
        if side == "right":
            tb(s, x + 0.15, cy - 0.22, w - 0.65, 0.44, label, 14, text_color, font=CODE, align=PP_ALIGN.RIGHT, anchor=MSO_ANCHOR.MIDDLE)
        else:
            tb(s, px + 0.25, cy - 0.22, w - 0.65, 0.44, label, 14, text_color, font=CODE, anchor=MSO_ANCHOR.MIDDLE)
        centers[label] = (px, cy)
    return centers


def wire(s, a, b, color, width=3.5):
    """Three straight segments from pin a to pin b, so wires never cross the boards diagonally."""
    (x1, y1), (x2, y2) = a, b
    mx = (x1 + x2) / 2
    for p, q in [((x1, y1), (mx, y1)), ((mx, y1), (mx, y2)), ((mx, y2), (x2, y2))]:
        if p != q:
            arrow(s, p[0], p[1], q[0], q[1], color, width, head=False)


ESP_BLUE, RELAY_BLUE, SENSOR_GREEN = "1F3B73", "1565C0", "2E7D32"
W_POWER, W_GND, W_SIGNAL, W_DATA = RED, DARK, YELLOW, TEAL

questions(SEC_Y, "01", "What's new in .NET 11")
section(SEC_G, "02", "Bringing C# to embedded devices", "")
map_slide("02 - the devices side of the house", ["devices"], (
    "На карті підсвічено ліву частину: пристрої. Тут три світи: Raspberry Pi з повним .NET 11 і GPIO, ESP32 з nanoFramework і найдешевші ESP8266 на Arduino. "
    "Хаб про них нічого не знає, крім того, що вони публікують у брокер. Тому для пристрою можна обрати будь-яку платформу, і C# тут на рівних з C++."))

s = new_slide(CONTENT, "Devices on the workbench", notes="")
DOOR_CROP, CO_CROP = (0, 0.2068, 0.2005, 0.0789), (0, 0, 0, 0.1718)
w1, w2 = cropped_width("chickendoor-prototype.png", 6.85, DOOR_CROP), cropped_width("co-detector.png", 6.85, CO_CROP)
px = X0 + (W - w1 - w2 - 0.4) / 2
photo(s, "chickendoor-prototype.png", px, Y0, 6.85, DOOR_CROP)
caption(s, px, Y0 + 6.85, w1, "ChickenDoor prototype", "ESP32-C6, two relays and a gear motor")
photo(s, "co-detector.png", px + w1 + 0.4, Y0, 6.85, CO_CROP)
caption(s, px + w1 + 0.4, Y0 + 6.85, w2, "CO detector", "NodeMCU (ESP8266), a gas sensor, a breadboard")

s = new_slide(CONTENT, "The lamp on the second floor", notes="")
rect(s, X0, Y0, W, 6.85, LAV2, name="Lamp card")
tb(s, X0 + 0.5, Y0 + 0.35, 9.0, 0.6, "Second floor door lamp", 28, DARK, font=HEAD)
tb(s, X0 + 0.5, Y0 + 1.0, 9.0, 0.5, "second-floor-door-lamp  -  ESP8266 / WifiLamp.ino", 18, PURPLE, font=CODE)
pw, ph, py = 3.6, 2.0, Y0 + 1.95
parts = [("ESP8266", "Wi-Fi board, runs the sketch", ESP_BLUE, WHITE), ("Relay", "a switch moved by a pin", RELAY_BLUE, WHITE), ("Lamp", "230 V, switched by the relay", "F2A900", DARK)]
gap = (W - 1.0 - len(parts) * pw) / (len(parts) - 1)
for k, (name, sub, col, fg) in enumerate(parts):
    px = X0 + 0.5 + k * (pw + gap)
    rect(s, px, py, pw, ph, col, MSO_SHAPE.ROUNDED_RECTANGLE, radius=0.1, name=f"Part {name}")
    tb(s, px, py + 0.35, pw, 0.6, name, 26, fg, font=HEAD, align=PP_ALIGN.CENTER)
    tb(s, px + 0.2, py + 1.1, pw - 0.4, 0.6, sub, 16, fg, align=PP_ALIGN.CENTER)
    if k < len(parts) - 1:
        arrow(s, px + pw + 0.15, py + ph / 2, px + pw + gap - 0.15, py + ph / 2, GREY, 3.5)
for i, (k, v) in enumerate([("ON", "the hub sends lamp/on, the pin goes LOW, the lamp lights up"),
                            ("OFF", "lamp/off, the pin goes HIGH, the lamp goes dark"),
                            ("STATUS", "the board reads its own pin and answers on or off")]):
    yy = Y0 + 4.4 + i * 0.75
    chip(s, X0 + 0.5, yy, 2.2, k, PURPLE, WHITE, 18, 0.58)
    tb(s, X0 + 3.0, yy, W - 3.5, 0.58, v, 21, DARK, anchor=MSO_ANCHOR.MIDDLE)

s = new_slide(CONTENT, "What is a pin", notes="")
esp = board(s, X0, Y0, 3.4, 6.85, "ESP8266", ESP_BLUE, [("3V3", RED), ("GND", "555555"), ("D1", YELLOW), ("D2", None), ("A0", None)], sub="NodeMCU board")
rx = X0 + 4.2; rw = XR - rx
for i, (t, d, col) in enumerate([("Digital output", "We set the pin: HIGH = 3.3 V, LOW = 0 V. It drives a relay, an LED, a buzzer.", YELLOW),
                                  ("Digital input", "We read the pin: HIGH or LOW. A button, a door contact, or the level we set ourselves.", NAVY),
                                  ("Power and ground", "3V3 and GND feed the module. Every signal is measured against GND.", RED)]):
    yy = Y0 + i * 2.35
    rect(s, rx, yy, rw, 2.1, LAV2, name=f"Pin kind {t}")
    rect(s, rx, yy, 0.18, 2.1, col, name=f"Pin kind bar {t}")
    tb(s, rx + 0.45, yy + 0.25, rw - 0.7, 0.6, t, 26, DARK, font=HEAD)
    tb(s, rx + 0.45, yy + 0.95, rw - 0.7, 1.0, d, 21, GREY)

s = new_slide(CONTENT, "The lamp - switch it and read it back", notes="")
esp = board(s, X0, Y0, 2.8, 4.6, "ESP8266", ESP_BLUE, [("VIN 5V", RED), ("GND", "555555"), ("D1", YELLOW)])
rel = board(s, X0 + 4.6, Y0, 2.5, 4.6, "Relay", RELAY_BLUE, [("VCC", RED), ("GND", "555555"), ("IN", YELLOW)], side="left")
wire(s, esp["VIN 5V"], rel["VCC"], W_POWER); wire(s, esp["GND"], rel["GND"], W_GND); wire(s, esp["D1"], rel["IN"], W_SIGNAL)
icon(s, "EA80", X0 + 7.6, Y0 + 1.55, 1.3, "F2A900", DARK)
tb(s, X0 + 7.3, Y0 + 2.95, 1.9, 0.9, ["COM / NO", "switch the lamp"], 14, GREY, align=PP_ALIGN.CENTER)
arrow(s, X0 + 7.1, Y0 + 2.2, X0 + 7.55, Y0 + 2.2, "F2A900", 4, head=False)
tb(s, X0, Y0 + 4.9, 9.2, 1.95, [[("Active-low relay: ", {"font": HEAD, "color": PURPLE}), ("LOW on IN switches the lamp on, HIGH switches it off.", {})],
                                [("Read back: ", {"font": HEAD, "color": PURPLE}), ("an output pin reports the level we last set.", {})]], 18, DARK, spacing=8)
code(s, X0 + 9.5, Y0, XR - X0 - 9.5, 6.85, """
const int lampPin = D1;

void resetPins() {
  pinMode(lampPin, OUTPUT);
  digitalWrite(lampPin, HIGH);  // off
}

CommandResult handleCommand(const String& command) {
  bool isOn = command == "lamp/on";
  digitalWrite(lampPin, isOn ? LOW : HIGH);
  device.publishTelemetry("lamp");
  return { true, readLampStatus() };
}

String readLampStatus() {
  JsonDocument doc;
  doc["status"] =
      digitalRead(lampPin) == LOW ? "on" : "off";
  ...
}""", "cs", 16, header="WifiLamp.ino (shortened)", name="Lamp code")

s = new_slide(CONTENT, "The same in C# - .NET IoT on a Raspberry Pi", notes="")
code(s, X0, Y0, W - cropped_width("pi-zero-bluetooth-relay.png", 6.85) - 0.35, 6.85, """
using System.Device.Gpio;

// the relay is active-low, like on the ESP8266
const int LampPin = 17;
using var gpio = new GpioController();
var lamp = gpio.OpenPin(LampPin, PinMode.Output, PinValue.High); // off

lamp.Write(PinValue.Low);                       // lamp on
var isOn = lamp.Read() == PinValue.Low;         // read it back
Console.WriteLine(isOn ? "on" : "off");

lamp.Write(PinValue.High);                      // lamp off""", "cs", 19, header="Sketch: compiles against System.Device.Gpio 4.2", name="Iot sketch")
pw = cropped_width("pi-zero-bluetooth-relay.png", 6.85)
photo(s, "pi-zero-bluetooth-relay.png", XR - pw, Y0, 6.85)
caption(s, XR - pw, Y0 + 6.85 - 0.95, pw, "Our Bluetooth relay", "Raspberry Pi Zero, a relay, GpioController")

s = new_slide(CONTENT, "The same in C# - nanoFramework", notes="")
code(s, X0, Y0, 11.4, 6.85, """
// the relay is active-low: Low switches it on
const int LampPin = 5;
var gpio = new GpioController();
var lamp = gpio.OpenPin(LampPin, PinMode.Output);
lamp.Write(PinValue.High);                      // off first

lamp.Write(PinValue.Low);                       // lamp on
var isOn = lamp.Read() == PinValue.Low;         // read it back
Debug.WriteLine(isOn ? "on" : "off");

lamp.Write(PinValue.High);                      // lamp off
Thread.Sleep(Timeout.Infinite);                 // keep the program alive""", "cs", 19, header="Sketch: compiles against nanoFramework.System.Device.Gpio", name="Nano sketch")
icon_rows(s, X0 + 11.8, Y0, XR - X0 - 11.8, [
    ("E9F5", "Same API names", "GpioController, PinMode, PinValue"),
    ("E950", "No operating system", "Main never ends, the firmware runs it"),
    ("E7B8", "Deploy over USB", "Visual Studio flashes and debugs the board")], step=2.25, d=0.9, dsize=17)

s = new_slide(CONTENT, "nanoFramework - the Fridge code", notes=(
    "Справжній код пристрою. WifiNetworkHelper підключає Wi-Fi і синхронізує час, M2Mqtt підключається по MQTT v5 з last will 'offline'. "
    "Проєкт SDK-style: nanoFramework.NET.Sdk, збирається через dotnet build, LangVersion preview. "
    "Нюанс: MetadataProcessor 4.x генерує PE-формат nanoFramework 2.0, який прошивка 1.x мовчки не завантажує, тому закріплено 3.x."))
code(s, X0, Y0, 10.0, 6.85, """
WifiNetworkHelper.ConnectDhcp(Config.WifiSsid, Config.WifiPassword,
    requiresDateTime: true, token: cts.Token);

var client = new MqttClient(Config.MqttHost, Config.MqttPort,
    false, null, null, MqttSslProtocols.None)
{ ProtocolVersion = MqttProtocolVersion.Version_5 };
client.Connect(DeviceId, user, password,
    willRetain: true, willQosLevel: MqttQoSLevel.AtLeastOnce,
    willFlag: true, willTopic: StatusTopic, willMessage: "offline",
    cleanSession: true, keepAlivePeriod: 30);
Publish(client, Topic("twin"), BuildTwinJson());

// LiebherrFridge.cs - every 60 seconds
using var response = _httpClient.Get(Config.FridgeApiBaseUrl
    + "/v1/devices/" + Config.FridgeId + "/controls/temperature");
Publish(client, Topic("telemetry/temperature"), json);""", "cs", 15, header="Devices / Fridge: Program.cs + LiebherrFridge.cs", name="Fridge code")
rx = X0 + 10.4
code(s, rx, Y0, XR - rx, 4.6, """
<Project Sdk="nanoFramework.NET.Sdk/1.0.0-preview.11">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <LangVersion>preview</LangVersion>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference
      Include="nanoFramework.M2Mqtt" />
    <PackageReference
      Include="nanoFramework.System.Device.Wifi" />
  </ItemGroup>
</Project>""", "xml", 14, header="SDK-style project", name="Fridge csproj")
tb(s, rx, Y0 + 4.95, XR - rx, 1.9, [[("dotnet build", {"font": CODE, "color": PURPLE}), (" works, no .nfproj", {})],
                                    "No DeviceSdk here: it needs full .NET, so the protocol is written by hand"], 19, DARK, spacing=8)

s = new_slide(CONTENT, "Why this runtime for this board", notes="")
rows = [("Device", "Board", "Runtime", "Why"),
        ("Hub, process device, camera", "Orange Pi 5 Pro", ".NET 11", "Linux and 4 GB: the full .NET, Frigate, the NPU"),
        ("Camera", "Raspberry Pi Zero 2 W", "Linux, no code of ours", "Only a camera stream for Frigate"),
        ("Lamp, pump, CO, sensors", "ESP8266", "Arduino (C++)", "About 80 KB RAM; not a nanoFramework target"),
        ("Fridge", "Raspberry Pi Pico W", "nanoFramework (C#)", "Wi-Fi and HTTPS in C#, no pins needed"),
        ("Bluetti bridge", "ESP32-C6", "Arduino (C++)", "Needs BLE MTU exchange, missing in nanoFramework")]
tbl = s.shapes.add_table(len(rows), 4, Inches(X0), Inches(Y0), Inches(W), Inches(0.88 * len(rows))).table
for ci, wv in enumerate((4.1, 3.4, 3.9, W - 11.4)): tbl.columns[ci].width = Inches(wv)
for ri, row in enumerate(rows):
    tbl.rows[ri].height = Inches(0.88)
    for ci, val in enumerate(row):
        cell = tbl.cell(ri, ci); cell.fill.solid()
        cell.fill.fore_color.rgb = rgb(PURPLE if ri == 0 or ci == 0 else (LAV if ri % 2 else LAV2))
        cell.margin_left = Inches(0.25); cell.vertical_anchor = MSO_ANCHOR.MIDDLE
        p = cell.text_frame.paragraphs[0]; p.text = ""
        r = p.add_run(); r.text = val
        set_run(r, 18, WHITE if (ri == 0 or ci == 0) else DARK, False, HEAD if (ri == 0 or ci == 0) else None)
rect(s, X0, Y0 + 5.65, W, 1.2, LAV, name="Bridge 03")
tb(s, X0 + 0.4, Y0 + 5.65, W - 0.8, 1.2, [[("Next:  ", {"font": HEAD, "color": PURPLE}),
   ("from the devices to the app that controls them - on every platform", {})]], 22, DARK, anchor=MSO_ANCHOR.MIDDLE)

# =====================================================================
# 03 MAUI
questions(SEC_G, "02", 'Bringing C# to embedded devices')
section(SEC_Y, "03", ".NET MAUI Everywhere", "Третя доповідь: .NET MAUI 11 і як вивести MAUI-застосунок за межі офіційних платформ, зокрема на Linux.")
map_slide("03 - the clients side of the house", ["clients"], (
    "Тепер права частина карти: клієнти. Home Management Client - один MAUI-проєкт, який працює на Android, iOS, macOS, Windows і Linux. "
    "Він говорить з хабом лише через REST API з тими самими контрактами, що й хаб. Подивимося, що нового в MAUI 11 і як застосунок потрапив на Linux."))

s = new_slide(CONTENT, ".NET MAUI 11 at a glance", notes=(
    "MAUI 11 коротко. Головне - CoreCLR замість Mono на всіх платформах і запуск тестів на пристроях через dotnet test. XAML: генерація коду під час збірки, C#-вирази прямо в розмітці замість конвертерів, неявні простори імен і ліниві ResourceDictionary. "
    "Контроли: Material 3 на Android, градієнти в BoxView, жест довгого натискання, бейджі на вкладках. Passkeys, параметри в маршрутах Shell, кластеризація маркерів на мапах. "
    "І, що найважливіше для цієї доповіді, - зовнішні платформні бекенди."))
tw_, th_ = (W - 3 * 0.35) / 4, 3.25
tiles = [("E9F5", "CoreCLR everywhere", "Mono is gone, Native AOT optional"),
         ("EE92", "dotnet test on devices", "androidtest, iostest templates"),
         ("E943", "XAML source gen", "Opt-in in 10, the default in 11"),
         ("E7C3", "C# in XAML", "Expressions replace converters"),
         ("F0E2", "Controls", "Material 3, gradients, long press, badges"),
         ("E83D", "Passkeys", "WebAuthn with platform biometrics"),
         ("E909", "Shell + Maps", "Route templates, pin clustering"),
         ("E7F8", "Platform backends", "Linux GTK4, macOS AppKit, WPF")]
for i, (cp, t, d) in enumerate(tiles):
    xx = X0 + (i % 4) * (tw_ + 0.35); yy = Y0 + (i // 4) * (th_ + 0.35)
    rect(s, xx, yy, tw_, th_, LAV2 if i < 7 else PURPLE, name=f"Tile {t}")
    icon(s, cp, xx + 0.3, yy + 0.3, 0.85, PURPLE if i < 7 else WHITE, WHITE if i < 7 else PURPLE)
    tb(s, xx + 0.3, yy + 1.3, tw_ - 0.6, 0.55, t, 23, DARK if i < 7 else WHITE, font=HEAD)
    tb(s, xx + 0.3, yy + 1.9, tw_ - 0.6, 1.2, d, 18, GREY if i < 7 else WHITE)

s = new_slide(CONTENT, "CoreCLR replaces Mono", notes="")
for i, (hdr, col, items) in enumerate([("Until .NET 10", GREY, ["Android and iOS: Mono", "Hub and Pi agent: CoreCLR", "Two JITs, two GCs, two sets of bugs"]),
                                       ("MAUI 11", PURPLE, ["Android and iOS: CoreCLR", "Hub and Pi agent: CoreCLR", "One runtime for the whole house"])]):
    yy = Y0 + i * 3.55
    hb = rect(s, X0, yy, hw2, 0.7, col, name=f"Runtime {hdr}")
    tb(s, X0 + 0.3, yy, hw2 - 0.6, 0.7, hdr, 22, WHITE, font=HEAD, anchor=MSO_ANCHOR.MIDDLE)
    rect(s, X0, yy + 0.7, hw2, 2.6, LAV2 if i else MUTED_BG, name=f"Runtime body {hdr}")
    tb(s, X0 + 0.35, yy + 0.95, hw2 - 0.7, 2.3, [[("-  ", {"color": col}), (t, {})] for t in items], 22, DARK, spacing=12)
code(s, X0 + hw2 + 0.3, Y0, hw2, 3.0, """
<PropertyGroup>
  <TargetFrameworks>net11.0-android;net11.0-ios</TargetFrameworks>
  <!-- CoreCLR is the default runtime -->
  <PublishAot Condition="'$(Configuration)' == 'Release'">
    true
  </PublishAot>
</PropertyGroup>""", "xml", 15, header="Optional Native AOT", name="Aot csproj")
icon_rows(s, X0 + hw2 + 0.3, Y0 + 3.3, hw2, [("E9F5", "One runtime for the whole house", "What lands in CoreCLR lands on the phone"),
                                             ("E9D9", "Same behavior as the hub", "One JIT and GC: no Mono-only surprises"),
                                             ("E7BA", "Plan a regression pass", "Reflection, interop, startup time")], step=1.2, d=0.8, col=TEAL, dsize=17)

s = new_slide(CONTENT, "XAML in MAUI 11", notes=(""))
lw = 2.6; cw = (W - lw - 0.3) / 2; rh = 1.12
for k, hdr in enumerate(["Before: Binding + helpers", "MAUI 11: C# expressions in XAML"]):
    hb = rect(s, X0 + lw + 0.15 + k * (cw + 0.15), Y0, cw, 0.6, GREY if k == 0 else PURPLE, name=f"Xaml head {k}")
    tf = hb.text_frame; tf.margin_left = Inches(0.2); tf.vertical_anchor = MSO_ANCHOR.MIDDLE
    r = tf.paragraphs[0].add_run(); r.text = hdr; set_run(r, 18, WHITE, False, HEAD)
XAML_ROWS = [('Converter: bool', 'IsVisible="{Binding IsConfigured,\n  Converter={StaticResource InvertedBoolConverter}}"', 'IsVisible="{!IsConfigured}"'), ('Converter: enum to color', 'BackgroundColor="{Binding Status,\n  Converter={StaticResource PresenceStatusToColorConverter}}"', 'BackgroundColor="{Status.Color}"'), ('StringFormat', 'Text="{Binding Dashboard.TotalDevices,\n  StringFormat=\'of {0} online\'}"', 'Text="{$\'of {Dashboard?.TotalDevices} online\'}"'), ('TargetNullValue', 'Text="{Binding Dashboard.Hub.LocalIp,\n  TargetNullValue=\'-\'}"', 'Text="{Dashboard?.Hub.LocalIp ?? \'-\'}"'), ('Display-only property', 'Text="{Binding HubTemperature}"\n// + HubTemperature in the view model', 'Text="{Dashboard?.Hub.TemperatureCelsius == null ? \'-\'\n  : $\'{Dashboard!.Hub.TemperatureCelsius:0.#} °C\'}"')]
for n, (label, before, after) in enumerate(XAML_ROWS):
    yy = Y0 + 0.75 + n * (rh + 0.1)
    tb(s, X0, yy + 0.25, lw, rh - 0.3, label, 17, DARK, font=HEAD)
    code(s, X0 + lw + 0.15, yy, cw, rh, before, "plain", 13, fill=MUTED_BG, name=f"Xaml before {n}")
    code(s, X0 + lw + 0.3 + cw, yy, cw, rh, after, "xml", 15, fill=LAV, name=f"Xaml after {n}")

s = new_slide(CONTENT, "Home Management client", notes=(
    "HomeManagement.Client - один MAUI-проєкт: Dashboard, Devices, Workflows, Cameras і Settings. REST-контракти лежать у HomeManagement.Shared і використовуються і хабом, і застосунком через згенеровані Refit-клієнти. "
    "Авторизація - заголовок X-API-Key. П'ять платформ з одного коду, і жовтим - та, якої MAUI офіційно не підтримує: Linux."))
pw = (W - 4 * 0.35) / 5
for i, (cp, t, tfm) in enumerate([("E8EA", "Android", "net11.0-android"), ("E8EA", "iOS", "net11.0-ios"),
                                  ("E7F8", "macOS", "net11.0-maccatalyst"), ("E977", "Windows", "net11.0-windows"),
                                  ("E7F8", "Linux", "net11.0 + GTK4")]):
    xx = X0 + i * (pw + 0.35)
    rect(s, xx, Y0, pw, 2.9, LAV2, name=f"Platform {t}")
    icon(s, cp, xx + (pw - 1.1) / 2, Y0 + 0.3, 1.1, YELLOW if t == "Linux" else PURPLE, DARK if t == "Linux" else WHITE)
    tb(s, xx + 0.1, Y0 + 1.55, pw - 0.2, 0.55, t, 24, DARK, font=HEAD, align=PP_ALIGN.CENTER)
    tb(s, xx + 0.1, Y0 + 2.15, pw - 0.2, 0.5, tfm, 15, GREY, font=CODE, align=PP_ALIGN.CENTER)
tb(s, X0, Y0 + 3.35, 6, 0.55, "Pages", 24, PURPLE, font=HEAD)
for i, t in enumerate(["Dashboard", "Devices", "Workflows", "Cameras", "Settings"]):
    chip(s, X0 + i * 2.05, Y0 + 4.0, 1.85, t, PURPLE, WHITE, 18, 0.6)
tb(s, X0 + 10.6, Y0 + 3.35, 7.8, 0.55, "Shared with the hub", 24, PURPLE, font=HEAD)
tb(s, X0 + 10.6, Y0 + 4.0, XR - X0 - 10.6, 2.8, [
    [("ApiContracts", {"font": CODE, "color": PURPLE}), (" in HomeManagement.Shared", {})],
    "Generated Refit clients, X-API-Key auth",
    "MJPEG camera streams proxied by the hub"], 21, DARK, spacing=8)
tb(s, X0, Y0 + 4.95, 10.2, 1.9, ["Same ViewModels, XAML and services on all five platforms.",
                                 "Only the host, storage and a few templates differ on Linux."], 21, GREY, spacing=8)

s = new_slide(CONTENT, "Where MAUI runs in .NET 11", notes=(
    "Офіційні цілі не змінилися: Android, iOS, Mac Catalyst і Windows через WinUI. У репозиторії dotnet/maui-labs з'явилися експериментальні бекенди від Microsoft: macOS на AppKit, Linux на GTK4 і Windows на WPF. "
    "XAML OnPlatform тепер розуміє GTK, macOS і WPF. Наш клієнт використовує спільнотний пакет Platform.Maui.Linux.Gtk4, який підключається через той самий механізм бекендів. "
    "Застереження: експериментальні бекенди не мають офіційної підтримки, а їхні API змінюються між релізами."))
gw = (W - 0.4) / 2
for i, (hdr, col, items, note) in enumerate([
        ("Official", PURPLE, ["Android", "iOS", "Mac Catalyst", "Windows (WinUI)"], "Supported by Microsoft"),
        ("Experimental: dotnet/maui-labs", NAVY, ["macOS (AppKit)", "Linux (GTK4)", "Windows (WPF)"], "Microsoft.Maui.Platforms.*")]):
    xx = X0 + i * (gw + 0.4)
    hb = rect(s, xx, Y0, gw, 0.8, col, name=f"Where {hdr}")
    tf = hb.text_frame; tf.margin_left = Inches(0.3); tf.vertical_anchor = MSO_ANCHOR.MIDDLE
    r_ = tf.paragraphs[0].add_run(); r_.text = hdr; set_run(r_, 22, WHITE, False, HEAD)
    rect(s, xx, Y0 + 0.8, gw, 2.95, LAV2, name=f"Where body {hdr}")
    tb(s, xx + 0.3, Y0 + 1.05, gw - 0.6, 2.0, [[("-  ", {"color": col}), (t, {})] for t in items], 22, DARK, spacing=10)
    tb(s, xx + 0.3, Y0 + 3.15, gw - 0.6, 0.5, note, 17, GREY, font=CODE if i == 1 else None)
rect(s, X0, Y0 + 3.95, W, 1.3, YELLOW, name="Gtk4 history")
tb(s, X0 + 0.35, Y0 + 4.0, W - 0.7, 1.2, [[("Linux (GTK4) started as Platform.Maui.Linux.Gtk4", {"font": HEAD})],
    "Redth's community backend moved into maui-labs as Microsoft.Maui.Platforms.Linux.Gtk4, and Home Management now runs on it."],
   19, DARK, spacing=6, anchor=MSO_ANCHOR.MIDDLE)
code(s, X0, Y0 + 5.45, W, 1.4, """
dotnet new install --prerelease Microsoft.Maui.Platforms.Linux.Gtk4.Templates
dotnet new maui-linux-gtk4 -n MyApp.Linux""", "sh", 17, name="Labs templates")

s = new_slide(CONTENT, "MAUI on Linux - GTK4 backend", notes="")
code(s, X0, Y0, hw2, 5.4, """
<PropertyGroup>
  <TargetFrameworks>net11.0;net11.0-android</TargetFrameworks>
  <MauiActiveBackend
    Condition="'$(TargetFramework)' == 'net11.0'">gtk</MauiActiveBackend>
</PropertyGroup>

<ItemGroup Condition="'$(TargetFramework)' == 'net11.0'">
  <MauiPlatformSpecificFolder Include="Platforms\\Gtk"
    BackendIdentity="gtk" ActivationProperty="MauiActiveBackend"
    ActivationValue="gtk" />
  <PackageReference Include="Microsoft.Maui.Platforms.Linux.Gtk4" />
</ItemGroup>""", "xml", 14, header="HomeManagement.Client.csproj", name="Gtk csproj")
code(s, X0 + hw2 + 0.3, Y0, hw2, 5.4, """
var builder = MauiApp.CreateBuilder();
builder
#if LINUX
    .UseMauiAppLinuxGtk4<App>()
#else
    .UseMauiApp<App>()
    .UseMauiCommunityToolkit(...)
#endif
    .ConfigureFonts(fonts => ...);

#if LINUX
builder.Services.AddSingleton<IPreferences>(new LinuxPreferences());
#else
builder.Services.AddSingleton(Preferences.Default);
#endif""", "cs", 14, header="MauiProgram.cs: the only Linux-specific part", name="MauiProgram gtk")
rect(s, X0, Y0 + 5.65, W, 1.2, LAV, name="Bridge 04")
MAUI_LABS = "https://github.com/dotnet/maui-labs/blob/main/platforms/references/PLATFORM_BACKEND_IMPLEMENTATION.md"
tb(s, 1.97, 9.01, 16.05, 0.37, MAUI_LABS, 22, PURPLE, font=HEAD, anchor=MSO_ANCHOR.MIDDLE)

# =====================================================================
# 04-07: title slides only
# =====================================================================
# 04 Aspire 17
questions(SEC_Y, "03", '.NET MAUI Everywhere')
section(SEC_G, "04", "Aspire 17", "")
map_slide("04 - the whole house on one machine", ["broker", "hub", "clients", "devices", "dev"], "")

s = new_slide(CONTENT, "Aspire 17 at a glance", notes="")
tiles = [("E9F5", "AddDotnetProject", "A project by its path: no ProjectReference, no AppHost SDK"),
         ("E80A", "New dashboard", "Resource table, logs, traces and a Terminals page"),
         ("E9D9", "aspire describe", "--format mermaid draws the resource graph")]
for i, (cp, t, d) in enumerate(tiles):
    xx = X0 + i * (tw3 + 0.35); yy = Y0
    rect(s, xx, yy, tw3, 6.85, LAV2, name=f"Aspire tile {t}")
    icon(s, cp, xx + 0.5, yy + 0.6, 1.5, PURPLE, WHITE)
    tb(s, xx + 0.5, yy + 2.6, tw3 - 1.0, 0.8, t, 34, DARK, font=HEAD)
    tb(s, xx + 0.5, yy + 3.6, tw3 - 1.0, 2.6, d, 24, GREY)

s = new_slide(CONTENT, "The Home Management AppHost", notes="")
code(s, X0, Y0, 11.6, 6.85, """
var builder = DistributedApplication.CreateBuilder(args);

var mqtt = builder.AddMosquitto("mqtt")
    .WithDataVolume();

var hub = builder.AddDotnetProject("homemanagement",
        "../HomeManagement/HomeManagement.csproj")
    .WithReference(mqtt)
    .WaitFor(mqtt);

builder.AddDotnetProject("homemanagement-client",
        "../HomeManagement.Client/HomeManagement.Client.csproj")
    .WithExplicitStart()
    .WaitFor(hub);

builder.AddDotnetProject("homemanagement-devices-processdevice",
        "../Devices/.../HomeManagement.Devices.ProcessDevice.csproj")
    .WithReference(mqtt)
    .WithExplicitStart()
    .WaitFor(hub);

builder.Build().Run();""", "cs", 15, header="HomeManagement.AppHost / AppHost.cs", name="AppHost code")
icon_rows(s, X0 + 12.0, Y0, XR - X0 - 12.0, [
    ("E968", "AddMosquitto", "Community Toolkit, a data volume"),
    ("E71B", "WithReference", "ConnectionStrings:mqtt"),
    ("E916", "WaitFor", "The broker first, then the hub"),
    ("E768", "WithExplicitStart", "Client and test device on demand")], step=1.75, d=0.9, dsize=18)

s = new_slide(CONTENT, "aspire run - the whole house on one machine", notes="")
# the speaker's recording, at the size and place they chose
movie(s, "aspire-run.mp4", 3.18, 2.34, 13.64, 8.81)

questions(SEC_G, "04", 'Aspire 17')
section(SEC_Y, "05", "Building Your Own IoT Hub with MQTT v5 and .NET", (
    "Четверта доповідь: серце будинку. Хаб, брокер Mosquitto і протокол пристроїв на MQTT v5: twin, status з last will, retained telemetry і команди з correlation data. "
    "Ми вже бачили пристрої і застосунок, тепер - що між ними."))
map_slide("05 - the heart of the house", ["broker", "hub", "devices"], "")
questions(SEC_Y, "05", 'Building Your Own IoT Hub with MQTT v5 and .NET')
section(SEC_G, "06", "Bringing AI to the Smart Home", (
    "П'ята доповідь: AI у розумному будинку. Хаб відкриває MCP-сервер, і агент може читати стан пристроїв, запускати дії і workflows. "
    "Логічне продовження хаба: той самий набір дій, що бачить людина в застосунку, тепер доступний агенту."))
map_slide("06 - agents join the house", ["ai", "hub"], "")
questions(SEC_G, "06", 'Bringing AI to the Smart Home')
# topic 07: the author shows the house map before the topic slide
map_slide("07 - the memory of the house", ["data"], "")
section(SEC_Y, "07", "Broken migration: how to overcome it and how to protect against it", "")
questions(SEC_Y, "07", 'Broken migration')
section(SEC_G, "08", "Finding the ideal architecture for Claude Code instructions", (
    "Сьома доповідь: як влаштувати інструкції для Claude Code. Увесь Home Management, який ми сьогодні бачили, значною мірою написано разом з Claude Code, "
    "і якість результату залежить від того, як побудовані CLAUDE.md, пам'ять і правила проєкту."))
map_slide("08 - how the house is built", ["dev"], "")

# Links
questions(SEC_G, "08", 'Claude Code instructions')
s = new_slide(CONTENT, "Links and samples", notes="Посилання на код і матеріали всіх доповідей.")
links = [("E943", "Home Management source", "https://github.com/VladislavAntonyuk/HomeManagement"),
         ("E909", "What's new in .NET 11", "https://learn.microsoft.com/dotnet/core/whats-new/dotnet-11/overview"),
         ("EA86", "What's new in C# 15", "https://learn.microsoft.com/dotnet/csharp/whats-new/csharp-15"),
         ("E950", ".NET IoT vs nanoFramework", "https://docs.nanoframework.net/content/getting-started-guides/dotnet-iot-core-vs-nanoframework.html"),
         ("E964", ".NET IoT libraries", "https://github.com/dotnet/iot"),
         ("E7F8", "Extending .NET MAUI to any platform", "https://vladislavantonyuk.github.io/articles/Extending-.NET-MAUI-to-Any-Platform/"),
         ("E8F1", "XAML C# expressions spec", "https://github.com/dotnet/maui/blob/main/docs/specs/XamlCSharpExpressions.md"),
         ("E9F5", "What's new in Aspire 17", "https://aspire.dev/whats-new/aspire-17/")]
lw = (W - 0.4) / 2
for i, (cp, t, url) in enumerate(links):
    xx = X0 + (i % 2) * (lw + 0.4); yy = Y0 + (i // 2) * 1.75
    cs_ = rect(s, xx, yy, lw, 1.55, LAV2, name=f"Link {t}")
    cs_.click_action.hyperlink.address = url
    icon(s, cp, xx + 0.3, yy + 0.3, 0.95, PURPLE)
    tb(s, xx + 1.5, yy + 0.2, lw - 1.7, 0.6, t, 22, DARK, font=HEAD)
    box = tb(s, xx + 1.5, yy + 0.8, lw - 1.7, 0.7, url.replace("https://", ""), 14, PURPLE)
    box.click_action.hyperlink.address = url

s = new_slide(THANKS, "Thank you!", keep=(0, 10), notes="Дякую! Питання.")
[p for p in s.placeholders if p.placeholder_format.idx == 10][0].text = "Questions?"
fade(s)

# ---------- speaker notes ----------
sys.path.insert(0, WORK)
from notes import NOTES
for anchor, els in hand_made.items():
    pos = next(i for i, sl in enumerate(prs.slides) if sl.shapes.title is not None and sl.shapes.title.text == anchor)
    slides_now = list(prs.slides)
    # when the topic slide follows the map (topic 07), the topic's own slides go after the topic slide
    while pos + 1 < len(slides_now) and slides_now[pos + 1].shapes.title is not None and slides_now[pos + 1].shapes.title.text in KEEP_AS_IS:
        pos += 1
    for k, el in enumerate(els):
        sld_ids.insert(pos + 1 + k, el)
for title, el in as_is.items():
    pos, gen = next((i, e) for i, (e, sl) in enumerate(zip(list(sld_ids), list(prs.slides)))
                    if sl.shapes.title is not None and sl.shapes.title.text == title and e is not el)
    prs.part.drop_rel(gen.rId)
    sld_ids.remove(gen)
    sld_ids.insert(pos, el)
    kept_slide = prs.part.related_part(el.rId).slide
    if kept_slide.slide_layout.name.startswith("Section"):
        for old in [sh for sh in kept_slide.shapes if sh.name in ("Speaker", "Speaker photo")]:
            old._element.getparent().remove(old._element)
        num = next(p.text for p in kept_slide.placeholders if p.placeholder_format.idx == 10)
        speaker(kept_slide, num)
    if title in NOTES:
        kept_slide.notes_slide.notes_text_frame.text = NOTES[title]
print("hand-made slides kept:", {k: len(v) for k, v in hand_made.items()}, "redesigned slides kept:", list(as_is))
kept_slides = {el.rId for els in hand_made.values() for el in els} | {el.rId for el in as_is.values()}
# kept slides bring their own ids; give any generated slide that collides with one of them a fresh id
kept_ids = {int(el.get("id")) for el in sld_ids if el.rId in kept_slides}
next_id = max(int(el.get("id")) for el in sld_ids) + 1
for el in sld_ids:
    if el.rId not in kept_slides and int(el.get("id")) in kept_ids:
        el.set("id", str(next_id)); next_id += 1

used = set()
for i, sl in enumerate(prs.slides):
    if i < 2 or sld_ids[i].rId in kept_slides:
        continue
    title = sl.shapes.title.text if sl.shapes.title is not None else None
    if title not in NOTES:
        raise SystemExit(f"no notes for slide {i + 1}: {title!r}")
    sl.notes_slide.notes_text_frame.text = NOTES[title]
    used.add(title)
unused = set(NOTES) - used - set(as_is)
if unused:
    raise SystemExit(f"unused notes: {unused}")

# the slide number field caches its text; keep it right for viewers that do not recompute fields
for i, sl in enumerate(prs.slides, 1):
    for fld in sl.shapes._spTree.iter(qn("a:fld")):
        if fld.get("type") == "slidenum":
            t = fld.find(qn("a:t"))
            if t is not None:
                t.text = str(i)

prs.save(OUT)
print("slides:", len(prs.slides))
