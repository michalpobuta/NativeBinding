#import <Foundation/Foundation.h>

NS_ASSUME_NONNULL_BEGIN

#define OK_MAGIC 42
#define OK_NAME @"objckit"

/// extern constant (a real symbol)
FOUNDATION_EXPORT NSString * const OKVersion;
FOUNDATION_EXPORT NSErrorDomain const OKErrorDomain;

typedef NS_ENUM(NSInteger, OKColor) {
    OKColorRed = 1,
    OKColorGreen = 2,
    OKColorBlue = 4,
};

typedef NS_OPTIONS(NSUInteger, OKFlags) {
    OKFlagsNone = 0,
    OKFlagsBold = 1 << 0,
    OKFlagsItalic = 1 << 1,
};

typedef struct OKPoint {
    double x;
    double y;
} OKPoint;

FOUNDATION_EXPORT OKPoint OKPointMake(double x, double y);
FOUNDATION_EXPORT double OKPointLength(OKPoint point);
FOUNDATION_EXPORT NSInteger OKAdd(NSInteger a, NSInteger b);

/// typed string enums (dictionary keys and values, round 3 of the hardening)
typedef NSString *OKParam NS_TYPED_EXTENSIBLE_ENUM;
FOUNDATION_EXPORT OKParam const OKParamName;
FOUNDATION_EXPORT OKParam const OKParamLevel;
typedef NSString *OKStatus NS_TYPED_ENUM;
FOUNDATION_EXPORT OKStatus const OKStatusGranted;
FOUNDATION_EXPORT OKStatus const OKStatusDenied;

/// a block type: string in, string out
typedef NSString * _Nonnull (^OKTransform)(NSString *input);

NS_ASSUME_NONNULL_END
