import Foundation

/// An embedded copy of SharedCore's Objective-C class (same runtime name, SCToken).
@objc(SCToken) public final class EmbeddedToken: NSObject {
    public let name: String
    public init(name: String) { self.name = name; super.init() }
}

public final class GammaService {
    public init() {}
    public func makeToken(name: String) -> EmbeddedToken { EmbeddedToken(name: name) }
}
