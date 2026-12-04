#!/usr/bin/env python3
"""Makes samples/comments-from-other-apps.pdf: a two-page form with comments and marks as other PDF apps add them.

FS-954's tests open it to check how Chainpen reads, shows, changes and leaves out other apps' comments. Page 1 has
the set screen A4 shows (a text box, a drawing, a rectangle, a highlight, a stamp and a sticky note with its pop-up),
plus a link, which isn't a comment. Page 2 has the less common ones: a locked stamp, a stamp locked as read-only, an
underline, an ellipse, a line with an arrowhead and a text box whose words are locked. Each has its own appearance,
author (/T) and date (/M), as Acrobat writes them. Plain Python, no packages:

    python3 build/make-comments-sample.py
"""

import zlib
from pathlib import Path

OUT = Path(__file__).resolve().parent.parent / "samples" / "comments-from-other-apps.pdf"
DATE = "D:20261202093000+10'00'"


def pdf_string(text):
    return "(" + text.replace("\\", "\\\\").replace("(", "\\(").replace(")", "\\)") + ")"


class Writer:
    def __init__(self):
        self.objects = []

    def add(self, body):
        self.objects.append(body)
        return len(self.objects)

    def reserve(self):
        self.objects.append(None)
        return len(self.objects)

    def set(self, number, body):
        self.objects[number - 1] = body

    def stream(self, dictionary, data):
        packed = zlib.compress(data.encode("latin-1"))
        return self.add((f"<<{dictionary}/Filter/FlateDecode/Length {len(packed)}>>\nstream\n", packed, "\nendstream"))

    def bytes(self, root):
        out = bytearray(b"%PDF-1.7\n%\xe2\xe3\xcf\xd3\n")
        offsets = []
        for number, body in enumerate(self.objects, start=1):
            offsets.append(len(out))
            out += f"{number} 0 obj\n".encode()
            if isinstance(body, tuple):
                out += body[0].encode("latin-1") + body[1] + body[2].encode("latin-1")
            else:
                out += body.encode("latin-1")
            out += b"\nendobj\n"
        xref = len(out)
        out += f"xref\n0 {len(self.objects) + 1}\n0000000000 65535 f \n".encode()
        for offset in offsets:
            out += f"{offset:010d} 00000 n \n".encode()
        out += f"trailer\n<</Size {len(self.objects) + 1}/Root {root} 0 R>>\nstartxref\n{xref}\n%%EOF\n".encode()
        return bytes(out)


w = Writer()
helvetica = w.add("<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>")
bold = w.add("<</Type/Font/Subtype/Type1/BaseFont/Helvetica-Bold/Encoding/WinAnsiEncoding>>")
fonts = f"/Font<</Helv {helvetica} 0 R/HeBo {bold} 0 R>>"


def appearance(rect, content, resources=""):
    left, bottom, right, top = rect
    return w.stream(f"/Type/XObject/Subtype/Form/BBox[{left} {bottom} {right} {top}]/Resources<<{resources}>>", content)


def annotation(page, subtype, number, rect, keys, content, resources="", flags=4):
    ap = appearance(rect, content, resources)
    left, bottom, right, top = rect
    return w.add(
        f"<</Type/Annot/Subtype/{subtype}/Rect[{left} {bottom} {right} {top}]/P {page} 0 R/NM(other-app-{number})"
        f"/T(Reception)/M({DATE})/F {flags}{keys}/AP<</N {ap} 0 R>>>>"
    )


def page_text(lines):
    parts = []
    for x, y, size, font, text in lines:
        parts.append(f"BT /{font} {size} Tf {x} {y} Td {pdf_string(text)} Tj ET")
    return "\n".join(parts)


def boxes(ys):
    return "\n".join(f"72 {y} 12 12 re S" for y in ys)


pages = w.reserve()
page1, page2 = w.reserve(), w.reserve()

form = page_text([
    (72, 760, 11, "HeBo", "Northside Community Clinic"),
    (72, 730, 20, "HeBo", "Patient consent form"),
    (72, 700, 10, "Helv", "Please read the following and tick each box that applies."),
    (92, 662, 10, "Helv", "I understand that my information is kept private."),
    (92, 632, 10, "Helv", "I consent to the treatment described to me."),
    (92, 602, 10, "Helv", "I agree to receive appointment reminders by SMS."),
    (92, 572, 10, "Helv", "I am 18 years of age or older."),
    (72, 500, 10, "Helv", "Full name"),
    (72, 450, 10, "Helv", "Signature"),
]) + "\n0.5 w " + boxes([660, 630, 600, 570]) + "\n72 495 m 400 495 l S 72 445 m 400 445 l S"
content1 = w.stream("", form)

# Page 1: what A4 shows.
annots1 = []
annots1.append(annotation(page1, "FreeText", 1, (300, 640, 520, 662),
    f"/Contents{pdf_string('Please tick this box too')}/DA(1 0 0 rg /Helv 11 Tf)/C[1 0 0]",
    "1 0 0 rg BT /Helv 11 Tf 302 646 Td (Please tick this box too) Tj ET", fonts))
annots1.append(annotation(page1, "Ink", 2, (66, 594, 92, 620),
    "/C[0 0 1]/BS<</W 2>>/InkList[[70 606 76 598 88 616]]",
    "0 0 1 RG 2 w 1 J 1 j 70 606 m 76 598 l 88 616 l S"))
annots1.append(annotation(page1, "Square", 3, (66, 560, 300, 586),
    "/C[0 0.5 0]/BS<</W 1.5>>",
    "0 0.5 0 RG 1.5 w 66.75 560.75 232.5 24.5 re S"))
annots1.append(annotation(page1, "Highlight", 4, (90, 658, 330, 674),
    "/C[1 1 0]/QuadPoints[90 674 330 674 90 658 330 658]/CA 0.4",
    "/GS0 gs 1 1 0 rg 90 658 240 16 re f", "/ExtGState<</GS0<</BM/Multiply/CA 0.4/ca 0.4>>>>"))
annots1.append(annotation(page1, "Stamp", 5, (420, 470, 540, 520),
    "/Name/Approved/Contents(RECEIVED)",
    "0.7 0 0 RG 2 w 422 472 116 46 re S BT /HeBo 18 Tf 0.7 0 0 rg 432 490 Td (RECEIVED) Tj ET", fonts))
sticky = w.reserve()
popup = w.add(f"<</Type/Annot/Subtype/Popup/Rect[460 600 580 680]/P {page1} 0 R/Parent {sticky} 0 R/F 28>>")
sticky_ap = appearance((540, 700, 560, 720), "1 0.85 0 rg 540 700 20 20 re f 0 g 544 714 m 556 714 l 544 708 m 556 708 l S")
w.set(sticky,
    f"<</Type/Annot/Subtype/Text/Rect[540 700 560 720]/P {page1} 0 R/NM(other-app-6)/T(Reception)/M({DATE})/F 28"
    f"/Contents{pdf_string('Please also initial page 2 where it says Office use. Thanks!')}/Name/Comment/C[1 0.85 0]"
    f"/Popup {popup} 0 R/AP<</N {sticky_ap} 0 R>>>>")
annots1 += [sticky, popup]
annots1.append(w.add("<</Type/Annot/Subtype/Link/Rect[72 756 260 772]/Border[0 0 0]/A<</S/URI/URI(https://example.org/)>>>>"))

# Page 2: the rest.
content2 = w.stream("", page_text([(72, 760, 16, "HeBo", "Office use"), (72, 700, 10, "Helv", "Checked by")]))
annots2 = []
annots2.append(annotation(page2, "Stamp", 7, (380, 720, 540, 780),
    "/Name/Final/Contents(APPROVED)",
    "0 0.4 0 RG 2 w 382 722 156 56 re S BT /HeBo 20 Tf 0 0.4 0 rg 395 742 Td (APPROVED) Tj ET", fonts, flags=4 | 128))
annots2.append(annotation(page2, "Stamp", 8, (380, 640, 540, 700),
    "/Name/Final/Contents(FILED)",
    "0.3 g 382 642 156 56 re f BT /HeBo 20 Tf 1 g 420 662 Td (FILED) Tj ET", fonts, flags=4 | 64))
annots2.append(annotation(page2, "Underline", 9, (72, 696, 130, 712),
    "/C[0 0 1]/QuadPoints[72 712 130 712 72 696 130 696]",
    "0 0 1 RG 1 w 72 697 m 130 697 l S"))
annots2.append(annotation(page2, "Circle", 10, (200, 560, 320, 620),
    "/C[0.6 0 0.6]/BS<</W 2>>",
    "0.6 0 0.6 RG 2 w 260 561 m 293 561 319 574 319 590 c 319 606 293 619 260 619 c 227 619 201 606 201 590 c "
    "201 574 227 561 260 561 c S"))
annots2.append(annotation(page2, "Line", 11, (60, 480, 330, 540),
    "/C[0 0 0]/BS<</W 1.5>>/L[70 490 320 530]/LE[/None/OpenArrow]",
    "0 G 1.5 w 70 490 m 320 530 l S 307 520 m 320 530 l 304 532 l S"))
annots2.append(annotation(page2, "FreeText", 12, (72, 400, 300, 420),
    f"/Contents{pdf_string('Office copy, do not change')}/DA(0 g /Helv 11 Tf)",
    "0 g BT /Helv 11 Tf 74 406 Td (Office copy, do not change) Tj ET", fonts, flags=4 | 512))

w.set(page1, f"<</Type/Page/Parent {pages} 0 R/MediaBox[0 0 595 842]/Resources<<{fonts}>>/Contents {content1} 0 R"
    f"/Annots[{' '.join(f'{n} 0 R' for n in annots1)}]>>")
w.set(page2, f"<</Type/Page/Parent {pages} 0 R/MediaBox[0 0 595 842]/Resources<<{fonts}>>/Contents {content2} 0 R"
    f"/Annots[{' '.join(f'{n} 0 R' for n in annots2)}]>>")
w.set(pages, f"<</Type/Pages/Kids[{page1} 0 R {page2} 0 R]/Count 2>>")
catalog = w.add(f"<</Type/Catalog/Pages {pages} 0 R>>")

OUT.write_bytes(w.bytes(catalog))
print(f"Wrote {OUT}")
