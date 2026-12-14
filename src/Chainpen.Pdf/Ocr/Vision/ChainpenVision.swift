// Apple Vision text recognition for Chainpen on macOS (FS-953), built into libchainpen-vision.dylib and called from
// C# through LibraryImport. .NET only binds Vision in the net-macos workload, which an Avalonia app doesn't use, so
// these few C functions are the whole bridge. Everything runs on the computer: Vision needs no network.
import CoreGraphics
import Foundation
import Vision

/// Reads the text in a BGRA image (premultiplied, as PDFium renders it) with Vision's accurate recogniser.
///
/// On success `result` points to UTF-8 text the caller frees with `chainpen_vision_free`: one line per piece of a word, in reading
/// order, as `line<TAB>left<TAB>top<TAB>width<TAB>height<TAB>confidence<TAB>joined<TAB>piece`, where the box is a share
/// of the image's width and height measured from its top-left corner, and joined is 1 when the piece follows the one
/// before it with no space between (a word is split from the punctuation around it). Returns 0, or a negative number if Vision failed.
@_cdecl("chainpen_vision_recognise")
public func chainpenVisionRecognise(
    _ pixels: UnsafeRawPointer, _ width: Int32, _ height: Int32, _ stride: Int32,
    _ result: UnsafeMutablePointer<UnsafeMutablePointer<CChar>?>
) -> Int32 {
    result.pointee = nil
    let length = Int(stride) * Int(height)
    guard width > 0, height > 0,
          let data = CFDataCreate(nil, pixels.assumingMemoryBound(to: UInt8.self), length),
          let provider = CGDataProvider(data: data),
          let image = CGImage(
              width: Int(width), height: Int(height), bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: Int(stride),
              space: CGColorSpaceCreateDeviceRGB(),
              bitmapInfo: CGBitmapInfo(rawValue: CGBitmapInfo.byteOrder32Little.rawValue | CGImageAlphaInfo.premultipliedFirst.rawValue),
              provider: provider, decode: nil, shouldInterpolate: false, intent: .defaultIntent)
    else { return -1 }

    // Accurate only: the spike found the fast recogniser falls apart on any noise (49.6% of words on scans).
    let request = VNRecognizeTextRequest()
    request.recognitionLevel = .accurate
    request.usesLanguageCorrection = true
    request.automaticallyDetectsLanguage = true
    do {
        try VNImageRequestHandler(cgImage: image).perform([request])
    } catch {
        return -2
    }

    // Vision's boxes are a share of the image with the origin at the bottom left; lines go top to bottom, then left
    // to right, so words that read on from one another stay together.
    var lines: [(box: CGRect, candidate: VNRecognizedText)] = []
    for observation in request.results ?? [] {
        if let best = observation.topCandidates(1).first {
            lines.append((box: observation.boundingBox, candidate: best))
        }
    }
    lines.sort { a, b in
        let apart: Bool = abs(a.box.midY - b.box.midY) > 0.006
        return apart ? a.box.midY > b.box.midY : a.box.minX < b.box.minX
    }

    var text = ""
    for (index, line) in lines.enumerated() {
        let lineBox = line.box, candidate = line.candidate
        let string = candidate.string
        // Pieces are runs of letters and digits, and runs of anything else that isn't a space, each with its own box:
        // a word's box shared evenly among its letters would put "Henderson" in the wrong place in "Henderson……90".
        // A piece written straight after another, with no space between, is marked as joined, so "$120.00" still
        // reads as one word.
        var cursor = string.startIndex
        var joined = false
        while cursor < string.endIndex {
            let character = string[cursor]
            if character.isWhitespace {
                cursor = string.index(after: cursor)
                joined = false
                continue
            }

            let isWord = character.isLetter || character.isNumber
            let end = string[cursor...].firstIndex(where: { $0.isWhitespace || ($0.isLetter || $0.isNumber) != isWord }) ?? string.endIndex
            let box = (try? candidate.boundingBox(for: cursor..<end))?.boundingBox ?? lineBox
            text += String(format: "%d\t%.6f\t%.6f\t%.6f\t%.6f\t%.3f\t%d\t", index, box.minX, 1 - box.maxY, box.width, box.height, candidate.confidence, joined ? 1 : 0)
            text += string[cursor..<end]
            text += "\n"
            cursor = end
            joined = true
        }
    }

    result.pointee = strdup(text)
    return 0
}

/// 1 while the Mac is in Low Power Mode, when reading pages in the background would cost battery the person chose
/// to save; 0 otherwise.
@_cdecl("chainpen_vision_low_power")
public func chainpenVisionLowPower() -> Int32 {
    ProcessInfo.processInfo.isLowPowerModeEnabled ? 1 : 0
}

/// Frees what `chainpen_vision_recognise` returned.
@_cdecl("chainpen_vision_free")
public func chainpenVisionFree(_ text: UnsafeMutablePointer<CChar>?) {
    free(text)
}
