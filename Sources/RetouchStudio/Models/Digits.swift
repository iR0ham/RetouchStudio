import Foundation

/// Numbers follow the language of the interface: Latin digits in English,
/// Persian-Indic digits in Persian, so a Persian screen reads as one script.
enum Digits {
    private static let persianDigits = Array("۰۱۲۳۴۵۶۷۸۹")

    static func num(_ value: Int) -> String {
        convert(String(value))
    }

    /// A percentage, written the way the language writes it.
    static func percent(_ value: Int) -> String {
        guard AppLanguage.current == .persian else { return "\(value)%" }
        return "\(num(value))٪"
    }

    /// A width × height readout with its unit token. The token is Latin in both
    /// languages — `MB`, `GB` and `px` are technical units, not words. In
    /// Persian the whole run is isolated left-to-right, because inside a
    /// right-to-left paragraph an unisolated run puts the unit in front of the
    /// numbers and swaps the pair ("px ۴۰۳۲ × ۲۲۶۸").
    static func pixelSize(_ width: Int, _ height: Int,
                          language: AppLanguage = .current) -> String {
        let run = "\(number(width, language)) × \(number(height, language)) px"
        return language == .persian ? isolate(run) : run
    }

    /// One pixel count, such as a brush diameter, under the same rule.
    static func pixels(_ value: Int, language: AppLanguage = .current) -> String {
        let run = "\(number(value, language)) px"
        return language == .persian ? isolate(run) : run
    }

    /// A size already formatted by `ByteCountFormatter` ("48.5 MB"). English
    /// gets it back untouched; Persian converts the digits and the decimal
    /// separator, keeps the unit token Latin, and isolates the run.
    ///
    /// The conversion is per character rather than per token, because that
    /// formatter spells some readings out in words: 0 bytes is "Zero KB" and a
    /// one-byte file is "1 byte", so a split into number plus unit does not
    /// always apply. Every Persian reading this produces is still one isolated
    /// left-to-right run — a spelled-out unit is two Latin words, and inside an
    /// RTL paragraph an unisolated pair of them can flip.
    static func size(_ formatted: String, language: AppLanguage = .current) -> String {
        guard language == .persian else { return formatted }
        let number = persian(digitized(formatted)).replacingOccurrences(of: ".", with: "٫")
        return isolate(number)
    }

    /// Puts a digit back where `.file` style wrote a word. The policy translates
    /// units, never quantities: an empty store was rendering as "Zero KB" in the
    /// Persian shell, which is English prose in a number's position. Only the
    /// leading word is touched, so the unit token after it still passes through
    /// untouched, and a reading that already starts with a digit is returned as
    /// delivered.
    private static func digitized(_ formatted: String) -> String {
        for word in ["Zero", "zero"] where formatted.hasPrefix(word) {
            return "0" + formatted.dropFirst(word.count)
        }
        return formatted
    }

    /// A left-to-right run inside right-to-left prose. The isolate pair
    /// (U+2066 … U+2069) keeps the run's internal order whatever the
    /// paragraph direction does around it.
    static func isolate(_ text: String) -> String { "\u{2066}\(text)\u{2069}" }

    private static func number(_ value: Int, _ language: AppLanguage) -> String {
        language == .persian ? persian(String(value)) : String(value)
    }

    /// Converts the Latin digits inside an already-formatted string and leaves
    /// every other character alone, so a mixed string keeps its punctuation.
    static func convert(_ text: String) -> String {
        guard AppLanguage.current == .persian else { return text }
        return persian(text)
    }

    /// The same conversion without asking the interface language, for a string
    /// that is already written in Persian (the Persian table speaks for
    /// itself, even when a test runs under the English default).
    static func persian(_ text: String) -> String {
        var out = ""
        out.reserveCapacity(text.count)
        for character in text {
            if character.isASCII,
               let value = character.wholeNumberValue,
               let index = Int(exactly: value),
               persianDigits.indices.contains(index) {
                out.append(persianDigits[index])
            } else {
                out.append(character)
            }
        }
        return out
    }
}

/// Presentation rule for text the app did not author: URLs and remote error
/// strings that reach a label. A Persian sentence may embed such a run (the
/// update failure line quotes the URL the download was redirected to, the
/// Model Manager verdict quotes whatever the transfer reported), and an
/// attacker-influenced string can carry directional controls of its own — an
/// RLO that reorders the sentence, or a stray PDI that closes the isolation
/// early and exposes the rest of the line. Same defect class as the recorded
/// bidi readout findings; the fix is the same convention: strip the directional
/// controls from the untrusted text, then present it as one isolated run.
///
/// Scope notes, so the severity is not oversold: these strings reach a status
/// label only. Nothing here is a control, nothing copies them, and the update
/// path never logs or persists them (`NSLog`/`os_log`/`Logger` match nothing in
/// `UpdateController.swift` or `UpdateVerification.swift`).
enum BidiSafe {
    /// Every explicit directional formatting or embedding control: the
    /// U+202A…U+202E block, the U+2066…U+2069 isolates, the U+200E/U+200F
    /// marks, and the deprecated U+206A…U+206F formatters.
    private static let controls: Set<Character> = [
        "\u{202A}", "\u{202B}", "\u{202C}", "\u{202D}", "\u{202E}",
        "\u{2066}", "\u{2067}", "\u{2068}", "\u{2069}",
        "\u{200E}", "\u{200F}",
        "\u{206A}", "\u{206B}", "\u{206C}", "\u{206D}", "\u{206E}", "\u{206F}",
    ]

    /// Removes directional controls and changes nothing else. Deleting rather
    /// than escaping keeps the visible text identical for every honest value,
    /// because a directional control has no visible glyph — only its reordering
    /// effect disappears.
    static func sanitize(_ text: String) -> String {
        guard text.unicodeScalars.contains(where: { $0.value >= 0x200E && $0.value <= 0x206F })
        else { return text }
        return String(text.filter { !controls.contains($0) })
    }

    /// The untrusted-run presentation: sanitized, and — in Persian only —
    /// wrapped in `Digits.isolate` so the sentence around it keeps its order.
    /// English needs no isolation; its paragraph direction already matches the
    /// run. The language is a parameter, like `Digits.pixelSize`, so a headless
    /// test can assert the Persian shape without persisting a language flip.
    static func untrusted(_ text: String, language: AppLanguage = .current) -> String {
        let clean = sanitize(text)
        return language == .persian ? Digits.isolate(clean) : clean
    }
}
