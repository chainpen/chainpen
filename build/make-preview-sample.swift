// Makes samples/saved-by-preview.pdf: a Chainpen working copy saved by macOS PDFKit, which Preview saves through,
// with the changes a person might make in Preview (FS-954, A11). Run on a Mac:
//
//     CHAINPEN_PREVIEW_SAMPLE=1 dotnet test --project tests/Chainpen.Pdf.Tests --filter-method "*Writes_the_input_for_the_Preview_sample*"
//     swift build/make-preview-sample.swift artifacts/preview-sample-input.pdf samples/saved-by-preview.pdf
//
// The input has a date, a tick, a cross, a rectangle, a signature, a drawing and a whiteout on page 1. Here the tick is
// moved 20 points right, the date retyped as 18/11/2026 and set in 24-point red, the cross deleted, the rectangle made
// half as wide again and twice as tall, the signature and the drawing made half as big again, and a sticky note added;
// then PDFKit saves the whole file anew, dropping Chainpen's record and every /NM.
import AppKit
import PDFKit

let arguments = CommandLine.arguments
guard arguments.count == 3, let document = PDFDocument(url: URL(fileURLWithPath: arguments[1])), let page = document.page(at: 0) else {
    fatalError("usage: make-preview-sample.swift <input.pdf> <output.pdf>")
}

let marks = page.annotations.filter { $0.type == "Stamp" && $0.bounds.width < 30 }.sorted { $0.bounds.minX < $1.bounds.minX }
marks[0].bounds = marks[0].bounds.offsetBy(dx: 20, dy: 0)
page.removeAnnotation(marks[1])
if let text = page.annotations.first(where: { $0.type == "FreeText" }) {
    text.contents = "18/11/2026"
    text.font = NSFont(name: "Helvetica", size: 24)
    text.fontColor = NSColor(srgbRed: 1, green: 0, blue: 0, alpha: 1)
}

func grow(_ annotation: PDFAnnotation, _ width: CGFloat, _ height: CGFloat) {
    let bounds = annotation.bounds
    annotation.bounds = CGRect(x: bounds.minX, y: bounds.maxY - bounds.height * height, width: bounds.width * width, height: bounds.height * height)
}

if let rectangle = page.annotations.first(where: { $0.type == "Square" }) {
    grow(rectangle, 1.5, 2)
}

if let signature = page.annotations.first(where: { $0.type == "Stamp" && $0.bounds.width > 100 }) {
    grow(signature, 1.5, 1.5)
}

if let drawing = page.annotations.first(where: { $0.type == "Ink" }) {
    grow(drawing, 1.5, 1.5)
}

let note = PDFAnnotation(bounds: CGRect(x: 500, y: 700, width: 20, height: 20), forType: .text, withProperties: nil)
note.contents = "Please initial page 2"
// PDFKit signs a new note with the Mac user's full name, which a committed sample mustn't carry.
note.userName = "Reception"
page.addAnnotation(note)
guard document.write(to: URL(fileURLWithPath: arguments[2])) else {
    fatalError("PDFKit couldn't save it.")
}
