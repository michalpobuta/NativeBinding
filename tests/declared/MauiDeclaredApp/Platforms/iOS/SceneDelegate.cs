// MAUI 11 / iOS 27 SDK: the scene lifecycle is required (MT7199); this is the MAUI 11 template's scene delegate,
// named in Info.plist. The app delegate's checks are unchanged (they find the MAUI page through ConnectedScenes).
using Foundation;

namespace MauiDeclaredApp;

[Register("SceneDelegate")]
public class SceneDelegate : MauiUISceneDelegate
{
}
