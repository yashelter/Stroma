using Stroma.Core;

namespace Stroma.Tests;

public sealed class ExerciseCatalogTests
{
    [Fact]
    public void BuiltInAndCustomNamesHaveExplicitMetadata()
    {
        ExerciseInfo known = ExerciseCatalog.Find("жим лёжа");
        ExerciseInfo custom = ExerciseCatalog.Find("Моё упражнение");
        Assert.Equal("Штанга", known.Equipment);
        Assert.Equal("Грудь и трицепс", known.Muscles);
        Assert.Equal("Не указано", custom.Equipment);
        Assert.Equal("Пользовательское", custom.Category);
    }
}
