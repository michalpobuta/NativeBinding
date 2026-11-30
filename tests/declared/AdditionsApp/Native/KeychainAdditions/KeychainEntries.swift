// SwiftAdditions of tests/declared/AdditionsApp: Swift written next to the app, compiled with KeychainAccess and bound
// into KeychainAccess.Binding.dll (module KeychainAccessAdditions, C# namespace KeychainAccessBinding).
import Foundation
import KeychainAccess

/// One item of `Keychain.allKeys(_:)`, which returns `[(String, String)]`: NativeBinding has no rule for a tuple, so the
/// library's own function is not bound (report.json: "tuple").
public struct KeychainEntry {
    public let service: String
    public let key: String
}

/// `Keychain.allKeys(_:)` with a struct instead of the tuple. `ItemClass` is the library's enum: in C# it is
/// `KeychainAccessBinding.ItemClass`, the same type the library's binding uses.
public func keychainEntries(_ itemClass: ItemClass) -> [KeychainEntry] {
    Keychain.allKeys(itemClass).map { KeychainEntry(service: $0.0, key: $0.1) }
}

/// `Keychain.allItems()` returns `[[String: Any]]` (a nested collection, no rule): the number of items. The parameter is
/// the library's `Keychain`, so C# passes the object it got from `Keychain.CreateWithService`.
public func keychainItemCount(_ keychain: Keychain) -> Int {
    keychain.allItems().count
}
