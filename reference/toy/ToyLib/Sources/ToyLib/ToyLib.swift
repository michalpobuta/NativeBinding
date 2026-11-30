import Foundation
import UIKit

public struct ImageRequest {
    public enum Priority: Int { case low, normal, high }
    public var url: URL
    public var priority: Priority
    public init(url: URL, priority: Priority = .normal) {
        self.url = url
        self.priority = priority
    }
}

public enum PipelineError: Error {
    case notFound(URL)
    case cancelled
}

public enum LoadResult {
    case success(image: UIImage, fromCache: Bool)
    case failure(PipelineError)
}

public protocol PipelineDelegate: AnyObject {
    func pipeline(_ pipeline: ImagePipeline, didFinish request: ImageRequest, bytes: Int)
}

public final class ImagePipeline {
    public static let shared = ImagePipeline()
    public weak var delegate: PipelineDelegate?
    public var maxConcurrent: Int = 4
    public private(set) var completed: Int = 0

    public init() {}

    public func image(for request: ImageRequest) async throws -> UIImage {
        try await Task.sleep(nanoseconds: 50_000_000)
        if request.url.path.hasSuffix("missing.png") { throw PipelineError.notFound(request.url) }
        completed += 1
        delegate?.pipeline(self, didFinish: request, bytes: 1234)
        return Self.render()
    }

    public func load(_ request: ImageRequest, completion: @escaping (LoadResult) -> Void) {
        Task {
            do { completion(.success(image: try await image(for: request), fromCache: false)) }
            catch let e as PipelineError { completion(.failure(e)) }
            catch { completion(.failure(.cancelled)) }
        }
    }

    public func describe(_ request: ImageRequest) -> String {
        "\(request.url.absoluteString) [\(request.priority)]"
    }

    public func isCached<Key: Hashable>(key: Key) -> Bool { false }

    public subscript(url: URL) -> UIImage? { nil }

    static func render() -> UIImage {
        UIGraphicsImageRenderer(size: CGSize(width: 8, height: 8)).image { _ in }
    }
}

public actor HitCounter {
    private var hits = 0
    public init() {}
    public func hit() -> Int { hits += 1; return hits }
}

open class BadgeView: UIView {
    public var count: Int = 0 { didSet { setNeedsDisplay() } }
    public init(count: Int) { self.count = count; super.init(frame: .zero) }
    public required init?(coder: NSCoder) { fatalError() }
    public func bump(by amount: Int = 1) { count += amount }
}

public struct Box<Value> {
    public var value: Value
    public init(_ value: Value) { self.value = value }
}

public protocol Processor {
    associatedtype Output
    func process(_ data: Data) -> Output
}

public func libraryVersion() -> String { "1.2.3" }

public func resourceText() -> String? {
    guard let url = Bundle.module.url(forResource: "hello", withExtension: "txt") else { return nil }
    return try? String(contentsOf: url, encoding: .utf8).trimmingCharacters(in: .whitespacesAndNewlines)
}
