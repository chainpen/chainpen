#!/usr/bin/env python3
"""Makes samples/notes-from-other-apps.pdf: a one-page form with notes as Acrobat writes them, with replies and states.

The notes tests (N6) open it to check how Chainpen reads other apps' notes and their threads. It has:

- other-note-1, a note (Text with a Popup) by Jordan Lee, answered by other-note-2 (Sam Ng) and other-note-3 (Jordan
  Lee, a reply to that reply), and resolved by other-note-4 (/StateModel /Review /State /Completed, by Sam Ng);
- other-note-5, a note with no replies;
- other-note-6, a text box, and other-note-7, a reply to it: not a note's thread.

Plain Python, no packages:

    python3 build/make-notes-sample.py
"""

import zlib
from pathlib import Path

OUT = Path(__file__).resolve().parent.parent / "samples" / "notes-from-other-apps.pdf"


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
fonts = f"/Font<</Helv {helvetica} 0 R>>"
pages = w.reserve()
page = w.reserve()
content = w.stream("", "BT /Helv 20 Tf 72 760 Td (Patient consent form) Tj ET\n"
                       "BT /Helv 10 Tf 72 700 Td (I agree to receive appointment reminders by SMS.) Tj ET")


def icon(rect):
    left, bottom, right, top = rect
    return w.stream(f"/Type/XObject/Subtype/Form/BBox[{left} {bottom} {right} {top}]",
                    f"1 0.85 0 rg {left} {bottom} {right - left} {top - bottom} re f")


def note(number, rect, author, created, words, keys="", flags=28, with_popup=True, appearance=True):
    left, bottom, right, top = rect
    me = w.reserve()
    annots = [me]
    popup = ""
    if with_popup:
        p = w.add(f"<</Type/Annot/Subtype/Popup/Rect[{right} {top - 100} {right + 180} {top}]/P {page} 0 R/Parent {me} 0 R/F 28/Open false>>")
        popup = f"/Popup {p} 0 R"
        annots.append(p)
    ap = f"/AP<</N {icon(rect)} 0 R>>" if appearance else ""
    w.set(me, f"<</Type/Annot/Subtype/Text/Rect[{left} {bottom} {right} {top}]/P {page} 0 R/NM(other-note-{number})"
              f"/T{pdf_string(author)}/CreationDate({created})/M({created})/F {flags}/Contents{pdf_string(words)}/Name/Comment"
              f"/C[1 0.85 0]{popup}{keys}{ap}>>")
    return me, annots


annots = []
first, made = note(1, (400, 690, 420, 710), "Jordan Lee", "D:20261203090000+10'00'", "Can the SMS reminders go to a landline?")
annots += made
reply, made = note(2, (400, 690, 420, 710), "Sam Ng", "D:20261203100000+10'00'", "Yes, they can.",
                   keys=f"/IRT {first} 0 R/RT/R", with_popup=False, appearance=False)
annots += made
answer, made = note(3, (400, 690, 420, 710), "Jordan Lee", "D:20261203110000+10'00'", "Thanks, Sam.",
                    keys=f"/IRT {reply} 0 R", with_popup=False, appearance=False)
annots += made
state, made = note(4, (400, 690, 420, 710), "Sam Ng", "D:20261203120000+10'00'", "Completed set by Sam Ng",
                   keys=f"/IRT {first} 0 R/StateModel/Review/State/Completed", flags=30, with_popup=False, appearance=False)
annots += made
other, made = note(5, (200, 600, 220, 620), "Reception", "D:20261204090000+10'00'", "Please initial page 2.")
annots += made
box_ap = w.stream("/Type/XObject/Subtype/Form/BBox[72 500 300 520]/Resources<<" + fonts + ">>",
                  "0 g BT /Helv 11 Tf 74 506 Td (Office copy) Tj ET")
box = w.add(f"<</Type/Annot/Subtype/FreeText/Rect[72 500 300 520]/P {page} 0 R/NM(other-note-6)/T(Reception)"
            f"/M(D:20261204090000+10'00')/F 4/Contents(Office copy)/DA(0 g /Helv 11 Tf)/AP<</N {box_ap} 0 R>>>>")
annots.append(box)
_, made = note(7, (72, 500, 92, 520), "Sam Ng", "D:20261204100000+10'00'", "Is this needed?",
               keys=f"/IRT {box} 0 R/RT/R", with_popup=False, appearance=False)
annots += made

w.set(page, f"<</Type/Page/Parent {pages} 0 R/MediaBox[0 0 595 842]/Resources<<{fonts}>>/Contents {content} 0 R"
            f"/Annots[{' '.join(f'{n} 0 R' for n in annots)}]>>")
w.set(pages, f"<</Type/Pages/Kids[{page} 0 R]/Count 1>>")
catalog = w.add(f"<</Type/Catalog/Pages {pages} 0 R>>")

OUT.write_bytes(w.bytes(catalog))
print(f"Wrote {OUT}")
