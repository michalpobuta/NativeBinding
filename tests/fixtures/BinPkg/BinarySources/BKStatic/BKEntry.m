#import "BKEntry.h"
@implementation BKEntry
+ (instancetype)entryNamed:(NSString *)name { BKEntry *e = [[self alloc] init]; e->_name = [name copy]; return e; }
@end
NSString *BKStaticVersion(void) { return @"bkstatic-1"; }
