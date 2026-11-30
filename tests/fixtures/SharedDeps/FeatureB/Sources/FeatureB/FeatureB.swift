import Foundation
import SharedCore

public final class BetaService {
    public init() {}

    /// Takes a SharedCore object in (the wrapper checks that it is a SharedCore.Token of this framework's copy).
    public func accept(_ token: Token) -> String { "\(token.name)#\(token.serial)" }

    /// Registers a SharedCore object in SharedCore's process-wide registry.
    public func register(_ token: Token) -> Int { Registry.register(token); return Registry.count }

    /// A Swift cast inside FeatureB: is this object a SharedCore.Token as this framework sees it?
    public func isToken(_ object: AnyObject) -> Bool { object is Token }

    public func bump() -> Int { Counter.shared.increment() }
    public func counterValue() -> Int { Counter.shared.value }
    public func tokensCreated() -> Int { Token.created }
    public func registryCount() -> Int { Registry.count }
    public func resourceText() -> String { Core.resourceText() }
    public func resourceBundlePath() -> String { Core.resourceBundlePath() }
    public func tokenClassIdentity() -> String { Core.tokenClassIdentity() }
    public func sharedCoreImage() -> String { Core.imagePath() }
}
