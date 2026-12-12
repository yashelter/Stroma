using Stroma.Core;
using Stroma.Core.Legacy;

namespace Stroma.Tests;

public sealed class AiProgramCodecTests
{
    [Fact]
    public void ExportIncludesSchemaAndValidJson()
    {
        ProgramDocument starter = StarterProgram.Create();
        string exported = AiProgramCodec.ExportProgramWithInstructions(starter, null);

        Assert.Contains("canonicalKey", exported);
        Assert.Contains("useSharedWeight", exported);
        (ProgramDocument? parsed, List<string> errors) = AiProgramCodec.ParseAndValidate(exported);
        Assert.Empty(errors);
        Assert.NotNull(parsed);
        Assert.Equal(starter.Workouts.Count, parsed!.Workouts.Count);
    }

    [Fact]
    public void ParseRejectsInvalidRepsAndNegativeWeight()
    {
        string badJson = """
        ```json
        {
          "name": "Bad",
          "workouts": [
            {
              "name": "Day 1",
              "exercises": [
                { "name": "Squat", "sets": 3, "minReps": 12, "maxReps": 8, "weight": -5, "step": 2.5, "restSeconds": 90, "progressionMode": "double" }
              ]
            }
          ]
        }
        ```
        """;

        (ProgramDocument? parsed, List<string> errors) = AiProgramCodec.ParseAndValidate(badJson);
        Assert.Null(parsed);
        Assert.True(errors.Count >= 2);
    }
}
