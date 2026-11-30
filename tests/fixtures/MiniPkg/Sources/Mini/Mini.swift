import Foundation
import UIKit

public struct Colors {
    public var primary: UIColor = .red
    public var opacity: Double = 1
    public init() {}
}

public struct Appearance {
    public var colors = Colors()
    public var cornerRadius: CGFloat? = nil
    public init() {}
}

public struct Config {
    public var appearance = Appearance()
    public var name: String = ""
    public let id: Int = 7
    public init() {}
    public init?(code: Int) { if code < 0 { return nil } }
}

public enum Failure: Error { case bad }

public enum Shade { case light, dark }

public final class Engine {
    public init() {}
    public var config = Config()
    public weak var observer: EngineObserver?
    public var shade: Shade = .light
    public func run(times: Int) throws -> Int { if times < 0 { throw Failure.bad }; return times }
    public func fetch(id: Int, completion: @escaping (Result<String, Error>) -> Void) { completion(.success("x\(id)")) }
    public func maybe(_ v: Int?) -> Double? { v.map(Double.init) }
    public func present(from: UIViewController, completion: ((Bool) -> Void)? = nil) {}
    public func present(from: UIViewController, completion: (() -> Void)? = nil) {}
    public func shades() -> [Shade] { [] }
    public func observers() -> [EngineObserver] { [] }
    public static func make(name: String = "engine", retries: Int = 3) -> Engine { Engine() }
}

public protocol EngineObserver: AnyObject {
    func engineDidStart(_ engine: Engine)
    func engine(_ engine: Engine, didProduce value: Int) -> Bool
    var label: String { get }
}

public extension EngineObserver {
    func engineDidStart(_ engine: Engine) {}
}

public struct Theme {
    public static var shared = Theme()
    public var tint = Colors()
    public init() {}
}

public struct Loader {
    public init() throws {}
}

public func log(_ message: @autoclosure () -> String) { _ = message() }

public func pick(_ x: Int, flag: Bool = false) -> Int { x }
public func pick<T>(_ x: T, flag: Bool = false) -> T { x }
