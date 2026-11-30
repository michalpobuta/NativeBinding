import Foundation
import SharedCore

public final class AlphaService {
    public init() {}

    /// Hands a SharedCore object out (C#: NSObject).
    public func makeToken(name: String) -> Token { Token(name: name) }

    /// Takes a SharedCore object in (the wrapper checks that it is a SharedCore.Token of this framework's copy).
    public func tokenSerial(_ token: Token) -> Int { token.serial }

    public func bump() -> Int { Counter.shared.increment() }
    public func counterValue() -> Int { Counter.shared.value }
    public func tokensCreated() -> Int { Token.created }
    public func registryCount() -> Int { Registry.count }
    public func resourceText() -> String { Core.resourceText() }
    public func resourceBundlePath() -> String { Core.resourceBundlePath() }
    public func tokenClassIdentity() -> String { Core.tokenClassIdentity() }
    public func sharedCoreImage() -> String { Core.imagePath() }
    /// The configuration SharedCore was compiled in (NB_SWIFT_DEBUG_BUILD or NB_SWIFT_RELEASE_BUILD).
    public func buildMode() -> String { BuildMode.name() }

    /// A pure Swift SharedCore type out (no rule today: type from an unwrapped module).
    public func sharedCounter() -> Counter { Counter.shared }

    /// A SharedCore Swift protocol in (no rule today).
    public func describe(_ d: Describer) -> String { d.describe() }
}
