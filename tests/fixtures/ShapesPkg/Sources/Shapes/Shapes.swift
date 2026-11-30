import Foundation
import UIKit
import SwiftUI
import Combine

public struct Config: Hashable, Codable { public var name: String; public var retries: Int?; public init(name: String) { self.name = name } }
public enum Mode: String, CaseIterable { case a, b }
public protocol Plain { func run(_ c: Config) -> [String: Any] }
public protocol WithSelf { func merged(with other: Self) -> Self }
public protocol WithAssoc { associatedtype Item; var items: [Item] { get } }
public typealias Handler = (Result<Config, Error>) -> Void
public final class Service: ObservableObject {
    public init() {}
    public func a(opt: String?, arr: [Config], dict: [String: Int], set: Set<String>) {}
    public func b(handler: @escaping Handler) {}
    public func c() -> (Int, String) { (1, "") }
    public func d(_ x: inout Int) {}
    public func e<T: Plain>(_ t: T) -> T { t }
    public func f(_ p: any Plain) {}
    public func g(_ p: Plain & Sendable) {}
    public func h() -> some View { Text("x") }
    public func i() -> AnyPublisher<Config, Never> { Just(Config(name: "")).eraseToAnyPublisher() }
    public func j() -> AsyncStream<Int> { AsyncStream { _ in } }
    public func k(_ t: Config.Type) {}
    public func l(@ViewBuilder content: () -> some View) {}
    public func m(_ kp: KeyPath<Config, String>) {}
    public func n(values: Int...) {}
    public func o(cb: @escaping (Int, String) async throws -> Bool) {}
    public func p() -> Box<Config> { Box(Config(name: "")) }
    public static func == (l: Service, r: Service) -> Bool { l === r }
    public subscript(i: Int) -> String { "" }
    public var onChange: ((Config) -> Void)?
    @Published public var state: Mode = .a
    public struct Nested { public var v: CGRect }
}
public struct Box<T> { public var value: T; public init(_ v: T) { value = v }; public func map<U>(_ f: (T) -> U) -> Box<U> { Box<U>(f(value)) } }
public struct Screen: View { public init(title: String) {}; public var body: some View { Text("") } }
open class BaseController: UIViewController { open func configure() {}; public var componentType: UIView.Type = UIView.self }
extension UIImageView { public func setRemote(_ url: URL) {} }
extension String { public var shout: String { uppercased() } }
@objc public class Legacy: NSObject { @objc public func ping() {}; public func swiftOnly(_ c: Config) {} }
public actor Store { public init() {}; public func get() -> Config? { nil } }
@MainActor public final class UIThing { public init() {}; public func show() {} }
