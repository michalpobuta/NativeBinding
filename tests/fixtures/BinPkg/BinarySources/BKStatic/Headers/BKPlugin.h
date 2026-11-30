#import <Foundation/Foundation.h>
NS_ASSUME_NONNULL_BEGIN
/// nothing in the wrapper references this class: only -ObjC keeps its object file
@interface BKPlugin : NSObject
- (NSString *)pluginName;
@end
NS_ASSUME_NONNULL_END
