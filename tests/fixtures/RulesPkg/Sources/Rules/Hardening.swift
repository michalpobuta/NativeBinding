import Foundation
import UIKit

// Fixtures for the generator hardening (docs/research/hardening-ios-generator.md); tests/apps/RulesApp runs them.

// MARK: A1 a weak delegate implemented in .NET whose .NET object is released

public protocol Advisor: AnyObject {
    func advice(for topic: String) -> String?
    func rating() -> Int
}

public final class Desk {
    /// kept by the library: its box in C# can be collected while the library object lives on
    public static let shared = Desk()
    public weak var advisor: Advisor?
    public init() {}
    public func ask(_ topic: String) -> String {
        guard let a = advisor else { return "no advisor" }
        return (a.advice(for: topic) ?? "nil") + "/\(a.rating())"
    }
}

// MARK: A5 collections whose content C# cannot constrain

public final class Tally {
    public init() {}
    public func total(_ values: [Int]) -> Int { values.reduce(0, +) }
    public func join(_ map: [String: String]) -> String { map.keys.sorted().map { "\($0)=\(map[$0] ?? "")" }.joined(separator: ",") }
    public func distinct(_ names: Set<String>) -> Int { names.count }
    public var weights: [String: Int] = ["a": 1]
    public func weightText() -> String { weights.keys.sorted().map { "\($0)=\(weights[$0] ?? 0)" }.joined(separator: ",") }
}

// MARK: A11 trailing closures: called many times, or once by convention

public final class Pump {
    public init() {}
    public func each(_ count: Int, body: @escaping (Int) -> Void) { for i in 0..<count { body(i) } }
    public func load(_ key: String, completion: @escaping (String) -> Void) { completion("v:" + key) }
    /// a library bug: the completion is called twice
    public func loadTwice(_ key: String, completion: @escaping (String) -> Void) { completion("1:" + key); completion("2:" + key) }
}

// MARK: A8 + A12 listeners: identity across add/remove, default implementation of a void requirement

public protocol Listener: AnyObject {
    func didStart(_ id: String)
    func didFinish(_ id: String)
}

public extension Listener {
    func didFinish(_ id: String) { Hub.record("default-finish:" + id) }
}

public final class Hub {
    nonisolated(unsafe) static var entries: [String] = []
    public static func record(_ s: String) { entries.append(s) }
    public static func log() -> String { entries.joined(separator: ",") }
    public static func clear() { entries = [] }
    var listeners: [Listener] = []
    public init() {}
    public func add(_ l: Listener) { listeners.append(l) }
    public func remove(_ l: Listener) { listeners.removeAll { $0 === l } }
    public var count: Int { listeners.count }
    public func run(_ id: String) { for l in listeners { l.didStart(id); l.didFinish(id) } }
}

// MARK: A9 a struct property of a main-actor class

public struct PanelStyle {
    public var title: String = "t"
    public var width: Double = 1
    public init() {}
}

@MainActor public final class Panel {
    public var style = PanelStyle()
    public init() {}
    public func render() -> String { "\(style.title)@\(style.width)" }
}

// MARK: A10 overloads that have the same C# signature

public final class Router {
    public init() {}
    public func route(_ path: String, didStart flag: Bool) -> String { "start:\(path):\(flag)" }
    public func route(_ path: String, didStop flag: Bool) -> String { "stop:\(path):\(flag)" }
}

// MARK: A6 a Swift class hierarchy

open class Shape {
    public let name: String
    public init(name: String) { self.name = name }
    public func describe() -> String { "shape:" + name }
    open func area() -> Double { 0 }
}

public final class Square: Shape {
    public let side: Double
    public init(side: Double) { self.side = side; super.init(name: "square") }
    public override func area() -> Double { side * side }
}

public func makeShape(_ square: Bool) -> Shape { square ? Square(side: 2) : Shape(name: "plain") }
public func nameOf(_ shape: Shape) -> String { shape.name }

/// a subclass box with a default initializer (its base box has none)
public final class Circle: Shape {
    public init() { super.init(name: "circle") }
}

// MARK: a failable initializer whose argument is checked: nil (failed) and an error (bad argument) stay apart

public final class Parsed {
    public let n: Int
    public init?(json: [String: Int]) {
        guard let v = json["n"] else { return nil }
        n = v
    }
}

// MARK: round 2: names of colliding members, optional numbers, documentation

/// A builder whose methods collide with its properties.
public final class Badge {
    /// The text shown on the badge.
    public private(set) var text = ""
    public init() {}
    /// Sets the text (builder style: the method has the property's name).
    @discardableResult public func text(_ text: String) -> Badge { self.text = text; return self }
    /// Width of the badge for a font size.
    public func width(for size: Double) -> Double { size * Double(text.count) }
    /// Width of the badge for a scale.
    public func width(at scale: Double) -> Double { scale }
    /// Half of a value, nil stays nil.
    public func half(_ value: Int?) -> Int? { value.map { $0 / 2 } }
    /// An optional count.
    public var limit: Int? = nil
}

// MARK: round 3: an Objective-C class written in Swift whose only initializer overrides its superclass's

public final class Pill: UIView {
    public override init(frame: CGRect) { super.init(frame: frame); backgroundColor = .systemBlue }
    @available(*, unavailable) required init?(coder: NSCoder) { fatalError("not used") }
    public var label: String { "pill \(Int(frame.width))" }
}

// MARK: round 3: an optional floating-point result of a protocol implemented in .NET (Lottie TextContentsScaleProvider)

public protocol Scaler: AnyObject {
    func scale(for value: Double) -> Double?
}

public func applyScaler(_ scaler: Scaler, _ value: Double) -> Double { scaler.scale(for: value) ?? -1 }

// MARK: round 4: a generic wrapper reached from a platform class (Kingfisher `imageView.kf.setImage(with:)`)

public struct Decorator<Base> {
    public let base: Base
    public init(_ base: Base) { self.base = base }
}

public protocol Decoratable: AnyObject {}

public extension Decoratable {
    /// The decorator of this object.
    var deco: Decorator<Self> { Decorator(self) }
}

extension UILabel: Decoratable {}

public extension Decorator where Base: UILabel {
    /// Sets the label's text in capitals.
    func shout(_ text: String) { base.text = text.uppercased() }
    var currentText: String { base.text ?? "" }
}

public extension Decorator where Base: UIButton {
    /// Only for buttons: not bound for UILabel.
    func press() {}
}

// MARK: round 4: a dictionary keyed by an Objective-C object class (Intercom registrationAttributes: [NSNumber: Any])

public func describeCodes(_ codes: [NSNumber: String]) -> String {
    codes.keys.sorted { $0.intValue < $1.intValue }.map { "\($0)=\(codes[$0] ?? "")" }.joined(separator: ",")
}
