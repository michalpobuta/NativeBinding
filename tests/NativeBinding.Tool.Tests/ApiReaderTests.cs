using NativeBinding.Tool.Api;
using Xunit;

namespace NativeBinding.Tool.Tests;

public class ApiReaderTests
{
    readonly ApiModule toy = Fixtures.Module("ToyLib");

    [Fact]
    public void ReadsTypesAndKinds()
    {
        Assert.Equal("Struct", Fixtures.Find(toy, "ImageRequest").DeclKind);
        Assert.Equal("Enum", Fixtures.Find(toy, "ImageRequest/Priority").DeclKind);
        Assert.Equal("Protocol", Fixtures.Find(toy, "PipelineDelegate").DeclKind);
        var badge = Fixtures.Find(toy, "BadgeView");
        Assert.Contains("UIKit.UIView", badge.SuperclassNames);
        Assert.True(badge.IsOpen);
    }

    [Fact]
    public void AsyncComesFromTheSymbolGraphAndThrowsFromTheDigester()
    {
        var image = Fixtures.Find(toy, "ImagePipeline/image(for:)");
        Assert.True(image.Sym!.IsAsync);
        Assert.True(image.Throwing);
        var describe = Fixtures.Find(toy, "ImagePipeline/describe(_:)");
        Assert.False(describe.Sym!.IsAsync);
        Assert.False(describe.Throwing);
    }

    [Fact]
    public void ParameterNamesLabelsEscapingAndDefaults()
    {
        var load = Fixtures.Find(toy, "ImagePipeline/load(_:completion:)");
        Assert.Equal(new[] { "_", "completion" }, load.Labels);
        Assert.Equal("request", load.Sym!.Params[0].Internal);
        Assert.False(load.Sym.Params[0].Escaping);
        Assert.True(load.Sym.Params[1].Escaping);
        Assert.Equal("@escaping (LoadResult) -> Void", load.Sym.Params[1].TypeText);

        var init = Fixtures.Find(toy, "ImageRequest/init(url:priority:)");
        Assert.False(init.Types[1].HasDefaultArg);
        Assert.True(init.Types[2].HasDefaultArg);
        Assert.Equal("ImageRequest.Priority", init.Sym!.Params[1].TypeText);   // default value stripped
    }

    [Fact]
    public void IsolationActorsAndWeakStorage()
    {
        Assert.True(Fixtures.Find(toy, "BadgeView").Sym!.IsMainActor);
        Assert.True(Fixtures.Find(toy, "BadgeView/bump(by:)").Sym!.IsMainActor);
        Assert.True(Fixtures.Find(toy, "HitCounter").Sym!.IsActor);
        var del = Fixtures.Find(toy, "ImagePipeline/delegate");
        Assert.Equal(1, del.Ownership);
        Assert.Equal("WeakStorage", del.Types[0].Name);
        Assert.Equal("Optional", del.AccessorType!.Name);   // real type comes from the getter
        Assert.True(del.HasSetter);
        Assert.False(Fixtures.Find(toy, "ImagePipeline/completed").HasSetter);   // private(set)
    }

    [Fact]
    public void GenericSignatureAndPayloadCases()
    {
        Assert.Equal("<Key where Key : Swift.Hashable>", Fixtures.Find(toy, "ImagePipeline/isCached(key:)").GenericSig);
        var lr = Fixtures.Find(toy, "LoadResult");
        Assert.True(Generation.Generator.HasPayload(lr.Members.First(m => m.Name == "success")));
        Assert.False(Generation.Generator.HasPayload(Fixtures.Find(toy, "ImageRequest/Priority").Members.First(m => m.Name == "low")));
    }

    [Fact]
    public void AnalyzeSplitsParametersFromFragments()
    {
        var frags = new List<ApiReader.Frag>
        {
            new("keyword", "func"), new("text", " "), new("identifier", "f"), new("text", "("),
            new("externalParam", "_"), new("text", " "), new("internalParam", "x"), new("text", ": "),
            new("keyword", "inout"), new("text", " "), new("typeIdentifier", "Int"), new("text", ", "),
            new("externalParam", "values"), new("text", ": "), new("typeIdentifier", "Int"), new("text", "..., "),
            new("externalParam", "cb"), new("text", ": "), new("attribute", "@escaping "), new("text", "(("),
            new("typeIdentifier", "Int"), new("text", ") "), new("keyword", "async"), new("text", " -> "),
            new("typeIdentifier", "Bool"), new("text", ") = { _ in true }) "), new("keyword", "async"), new("text", " "),
            new("keyword", "throws"), new("text", " -> "), new("typeIdentifier", "String"),
        };
        var info = new SymbolInfo();
        ApiReader.Analyze(info, frags);
        Assert.Equal(3, info.Params.Count);
        Assert.True(info.Params[0].InOut);
        Assert.Equal("x", info.Params[0].Internal);
        Assert.True(info.Params[1].Variadic);
        Assert.True(info.Params[2].Escaping);
        Assert.True(info.Params[2].Async);
        Assert.True(info.IsAsync);
        Assert.Equal("String", info.ReturnText);
    }

    [Theory]
    [InlineData("(a: Int, b: (Int) -> Void) where T: X", " where ", 26)]
    [InlineData("[A: B] -> C", " -> ", 6)]
    [InlineData("(x) -> (y) -> z", " -> ", 3)]
    public void TopLevelIndexIgnoresNesting(string s, string needle, int expected) =>
        Assert.Equal(expected, ApiReader.TopLevelIndex(s, needle));
}
