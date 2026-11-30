#import "OKTypes.h"
#include <math.h>

NSString * const OKVersion = @"1.0-objckit";
NSErrorDomain const OKErrorDomain = @"OKErrorDomain";
OKParam const OKParamName = @"name";
OKParam const OKParamLevel = @"level";
OKStatus const OKStatusGranted = @"granted";
OKStatus const OKStatusDenied = @"denied";

OKPoint OKPointMake(double x, double y) { OKPoint p; p.x = x; p.y = y; return p; }
double OKPointLength(OKPoint point) { return sqrt(point.x * point.x + point.y * point.y); }
NSInteger OKAdd(NSInteger a, NSInteger b) { return a + b; }
