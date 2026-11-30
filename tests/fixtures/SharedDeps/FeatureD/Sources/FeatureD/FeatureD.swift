import Foundation
import SharedCore

public final class DeltaService {
    public init() {}
    /// The name of a SharedCore token created through another package.
    public func describe(_ token: Token) -> String { "\(token.name)@\(token.serial)" }
    public func bump() -> Int { Counter.shared.increment() }
    public func counterValue() -> Int { Counter.shared.value }
    public func registryCount() -> Int { Registry.count }
    public func sharedCoreImage() -> String { Core.imagePath() }
}
