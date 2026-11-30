import Foundation

/// An @objc class of a module that is not wrapped: bound opaquely by its Objective-C name.
@objc(RBToken) public final class Token: NSObject {
    @objc public let value: String
    public init(value: String) { self.value = value }
}
