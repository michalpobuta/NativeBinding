import Foundation

/// An Objective-C visible class: C# sees it as NSObject through the feature packages' bindings.
@objc(SCToken) public final class Token: NSObject {
    public let name: String
    public let serial: Int

    public init(name: String) {
        Token.created += 1
        self.name = name
        self.serial = Token.created
        super.init()
    }

    /// Process-wide state: how many tokens this copy of SharedCore created.
    public private(set) static var created = 0
}

/// A pure Swift class with a process-wide instance.
public final class Counter {
    public static let shared = Counter()
    public private(set) var value = 0
    public init() {}
    @discardableResult public func increment() -> Int { value += 1; return value }
}

/// A process-wide registry of tokens.
public enum Registry {
    static var tokens: [Token] = []
    public static func register(_ token: Token) { tokens.append(token) }
    public static var count: Int { tokens.count }
}

/// A Swift protocol (no @objc).
public protocol Describer {
    func describe() -> String
}

public enum Core {
    /// The text of the bundled resource, read through Bundle.module.
    public static func resourceText() -> String {
        guard let url = Bundle.module.url(forResource: "shared-core", withExtension: "txt"),
              let s = try? String(contentsOf: url, encoding: .utf8) else { return "missing" }
        return s.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    /// Where Bundle.module of this copy of SharedCore lives (which framework carries the bundle).
    public static func resourceBundlePath() -> String { Bundle.module.bundlePath }

    /// Identity of the Token class metadata in this copy of SharedCore.
    public static func tokenClassIdentity() -> String { String(UInt(bitPattern: ObjectIdentifier(Token.self).hashValue), radix: 16) }

    /// Which image (framework binary) defines this copy of SharedCore's code.
    public static func imagePath() -> String { Bundle(for: Token.self).bundlePath }
}

/// Which configuration this copy of SharedCore was compiled in: the string of the other branch is not in the binary
/// (docs/research/build-layer-hardening.md, A2: a Release app must not ship Debug-configuration Swift code).
public enum BuildMode {
    public static func name() -> String {
        #if DEBUG
        return "NB_SWIFT_DEBUG_BUILD"
        #else
        return "NB_SWIFT_RELEASE_BUILD"
        #endif
    }
}
