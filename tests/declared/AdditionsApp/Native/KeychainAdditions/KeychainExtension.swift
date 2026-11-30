// SwiftAdditions written the way a Swift developer extends a type: members of an extension of the library's Keychain.
// They are bound as members of the C# type KeychainAccessBinding.Keychain (docs/design-notes.md, "User additions").
import Foundation
import KeychainAccess

public extension Keychain {
    /// This keychain's keys (`allKeys()`) with its service, as the additions' struct.
    func allEntries() -> [KeychainEntry] {
        allKeys().map { KeychainEntry(service: service, key: $0) }
    }

    /// The number of keys this keychain holds.
    var entryCount: Int { allKeys().count }

    /// A keychain for a service: a static member returning the library's own type.
    static func shared(service: String) -> Keychain { Keychain(service: service) }

    /// Whether another keychain uses the same service: the library's type as a parameter.
    func sameService(as other: Keychain) -> Bool { service == other.service }
}
