#import "BKEntry.h"
@implementation BKEntry (Tag)
- (NSString *)tag { return [@"tag:" stringByAppendingString:self.name]; }
@end
