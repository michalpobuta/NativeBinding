import Foundation
import UIKit
import SwiftUI
import RulesBase

// MARK: @objc protocol bound directly; @objc enum with explicit raw values

@objc public enum Edge: Int { case top = 1, bottom = 5, leading = -2 }

@objc(RLSizing) public protocol Sizing: AnyObject {
    var edge: Edge { get }
    @objc optional func scale(for value: CGFloat) -> CGFloat
    @objc optional func unsupported(_ p: UnsafeMutablePointer<Int>)
}

public final class Measurer: NSObject {
    public weak var sizing: Sizing?
    public let tag: String
    public init(tag: String) { self.tag = tag; super.init() }
    public func describe() -> String {
        guard let s = sizing else { return "none" }
        return "edge=\(s.edge.rawValue) scale=\(s.scale?(for: 2) ?? -1)"
    }
}

// MARK: protocols without a .NET implementation: library values only (refines a library protocol, Self result,
// requirement whose protocol extension supplies default arguments)

public protocol Named { var name: String { get } }

public protocol Builder: Named {
    func with(name: String) -> Self
    func build() -> String
}

struct DefaultBuilder: Builder {
    var name = "default"
    func with(name: String) -> DefaultBuilder { DefaultBuilder(name: name) }
    func build() -> String { "built:" + name }
}

public func makeBuilder() -> any Builder { DefaultBuilder() }

public protocol Greeter: CustomStringConvertible {
    func greet(_ who: String, loud: Bool) -> String
}

public extension Greeter {
    func greet(_ who: String, loud: Bool = false) -> String { loud ? "HELLO \(who.uppercased())" : "hello \(who)" }
}

struct EnglishGreeter: Greeter { var description: String { "en" } }

public func makeGreeter() -> any Greeter { EnglishGreeter() }

// MARK: throwing and async requirements implemented in .NET

public protocol Source: AnyObject {
    func load(_ key: String) throws -> String
    func fetch(_ key: String) async throws -> String
}

public final class Consumer {
    let source: Source
    public init(source: Source) { self.source = source }
    public func loadAll(_ keys: [String]) -> String {
        keys.map { k in (try? source.load(k)) ?? "!" + k }.joined(separator: ",")
    }
    public func fetch(_ key: String) async throws -> String { try await source.fetch(key) }
}

// MARK: collections of protocol existentials (checked element by element)

public protocol Value {}
extension String: Value {}
extension NSNumber: Value {}
extension Date: Value {}

public final class Store {
    public init() {}
    public private(set) var values: [String: Value] = [:]
    public func register(_ values: [String: Value]) { self.values.merge(values) { _, new in new } }
    public func count(_ items: [Value]) -> Int { items.count }
    public func describe() -> String {
        values.keys.sorted().map { k in
            switch values[k] {
            case let s as String: return "\(k)=s:\(s)"
            case let n as NSNumber: return "\(k)=n:\(n)"
            case is Date: return "\(k)=date"
            default: return "\(k)=?"
            }
        }.joined(separator: ",")
    }
}

// MARK: throwing function returning an optional

public enum LookupError: Error { case bad }

public func lookup(_ key: String) throws -> String? {
    if key == "bad" { throw LookupError.bad }
    return key == "known" ? "found" : nil
}

// MARK: C# constructor collision -> factory

public final class Ticket {
    public let kind: String
    public init(token: String) { kind = "token:" + token }
    public init(secret: String) { kind = "secret:" + secret }
}

// MARK: Self results

public final class Counter {
    public private(set) var count = 0
    public init() {}
    @discardableResult public func bump() -> Self { count += 1; return self }
}

// MARK: subclass of a generic class (no Objective-C name): created and returned as UIViewController

public struct Card: View {
    let title: String
    public init(title: String) { self.title = title }
    public var body: some View { Text(title) }
}

public final class CardController: UIHostingController<Card> {
    public init(title: String) { super.init(rootView: Card(title: title)); self.title = title }
    @MainActor required dynamic init?(coder aDecoder: NSCoder) { fatalError("not used") }
}

// MARK: class & @objc protocol composition behind a typealias (checked before the call)

@objc public protocol Labeled { var label: String { get } }
public typealias LabeledView = UIView & Labeled
@MainActor public func labelOf(_ view: LabeledView) -> String { view.label }

// MARK: closure returning Result<Void, Error>

public func validate(_ value: String, with check: (String) -> Result<Void, Error>) -> String {
    switch check(value) {
    case .success: return "ok"
    case .failure(let e): return "failed: " + (e as NSError).domain
    }
}

// MARK: async closure called by the library

public func resolve(_ provider: @escaping () async throws -> String) async throws -> String {
    "resolved:" + (try await provider())
}

// MARK: @objc class from a module that is not wrapped; Set of scalars

public func makeToken(_ value: String) -> Token { Token(value: value) }
public func tokenValue(_ token: Token) -> String { token.value }
public func sum(_ values: Set<Int>) -> Int { values.reduce(0, +) }

// MARK: a default-argument variant is bound but the full signature is not ([Edge] has no rule): fullSignature false

public func note(_ text: String, edges: [Edge] = []) -> String { text + ":" + edges.map { "\($0.rawValue)" }.joined(separator: ",") }

// MARK: [String: any Sendable] (Alamofire `Parameters`): explicit conversion of known Foundation values

public typealias RLParameters = [String: any Sendable]

public final class ParamSink {
    /// how many times the library function ran (a rejected value must fail before it)
    public static var calls = 0
    public init() {}
    public func describe(_ path: String, parameters: RLParameters? = nil, tag: String = "") -> String {
        ParamSink.calls += 1
        return path + " " + (parameters.map { ParamSink.render($0) } ?? "nil") + (tag.isEmpty ? "" : " #" + tag)
    }
    public func list(_ values: [any Sendable]) -> String { ParamSink.render(values) }
    public func one(_ value: any Sendable) -> String { ParamSink.render(value) }
    public var lastParameters: RLParameters = ["fixed": 1]

    static func render(_ v: any Sendable) -> String {
        switch v {
        case let b as Bool: return "Bool(\(b))"
        case let i as Int: return "Int(\(i))"
        case let d as Double: return "Double(\(d))"
        case let s as String: return "String(\(s))"
        case is NSNull: return "null"
        case let d as Date: return "Date(\(Int(d.timeIntervalSince1970)))"
        case let d as Data: return "Data(\(d.count))"
        case let u as URL: return "URL(\(u.absoluteString))"
        case let a as [any Sendable]: return "[" + a.map(render).joined(separator: ",") + "]"
        case let d as [String: any Sendable]: return "{" + d.keys.sorted().map { "\($0):" + render(d[$0]!) }.joined(separator: ",") + "}"
        default: return "other(\(type(of: v)))"
        }
    }
}
