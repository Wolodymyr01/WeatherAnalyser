namespace WeatherAnalyser.Core.ClothingAdvisor.Physiology;

/// <summary>
/// CA-05.04 (#116): Versioned optional anthropometry profile with explicit ref-adult-v1 defaults
/// matching sci-spec-v1 and validated physiological bounds.
/// </summary>
public sealed record AnthropometryProfile
{
    public const string DefaultProfileId = "ref-adult-v1";

    public string ProfileId { get; }
    public double HeightM { get; }
    public double WeightKg { get; }
    public double BodyFatPct { get; }
    public int AgeYears { get; }
    public BiologicalSex Sex { get; }
    public double CardiacIndexLPerMinM2 { get; }
    public BsaEquation BsaEquation { get; }
    public BmrEquation BmrEquation { get; }

    public static AnthropometryProfile ReferenceAdultV1 { get; } = new(
        DefaultProfileId,
        heightM: 1.72,
        weightKg: 74.43,
        bodyFatPct: 15.0,
        ageYears: 20,
        sex: BiologicalSex.Male,
        cardiacIndexLPerMinM2: 2.59,
        bsaEquation: BsaEquation.DuBois,
        bmrEquation: BmrEquation.HarrisBenedict);

    public AnthropometryProfile(
        string profileId,
        double heightM,
        double weightKg,
        double bodyFatPct,
        int ageYears,
        BiologicalSex sex = BiologicalSex.Male,
        double cardiacIndexLPerMinM2 = 2.59,
        BsaEquation bsaEquation = BsaEquation.DuBois,
        BmrEquation bmrEquation = BmrEquation.HarrisBenedict,
        bool allowBroadResearchBounds = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);

        var minH = allowBroadResearchBounds ? 0.50 : 1.20;
        var maxH = allowBroadResearchBounds ? 3.00 : 2.25;
        var minW = allowBroadResearchBounds ? 20.0 : 35.0;
        var maxW = allowBroadResearchBounds ? 200.0 : 180.0;
        var minFat = allowBroadResearchBounds ? 1.0 : 5.0;
        var maxFat = allowBroadResearchBounds ? 90.0 : 55.0;
        var minAge = allowBroadResearchBounds ? 5 : 18;
        var maxAge = allowBroadResearchBounds ? 100 : 90;

        if (!double.IsFinite(heightM) || heightM < minH || heightM > maxH)
            throw new ArgumentOutOfRangeException(nameof(heightM), $"HeightM ({heightM}) must be in [{minH}, {maxH}] m.");
        if (!double.IsFinite(weightKg) || weightKg < minW || weightKg > maxW)
            throw new ArgumentOutOfRangeException(nameof(weightKg), $"WeightKg ({weightKg}) must be in [{minW}, {maxW}] kg.");
        if (!double.IsFinite(bodyFatPct) || bodyFatPct < minFat || bodyFatPct > maxFat)
            throw new ArgumentOutOfRangeException(nameof(bodyFatPct), $"BodyFatPct ({bodyFatPct}) must be in [{minFat}, {maxFat}] %.");
        if (ageYears < minAge || ageYears > maxAge)
            throw new ArgumentOutOfRangeException(nameof(ageYears), $"AgeYears ({ageYears}) must be in [{minAge}, {maxAge}].");
        if (!double.IsFinite(cardiacIndexLPerMinM2) || cardiacIndexLPerMinM2 < 1.5 || cardiacIndexLPerMinM2 > 4.5)
            throw new ArgumentOutOfRangeException(nameof(cardiacIndexLPerMinM2), "CardiacIndex must be in [1.5, 4.5] L/(min*m2).");
        if (!Enum.IsDefined(sex))
            throw new ArgumentOutOfRangeException(nameof(sex));
        if (!Enum.IsDefined(bsaEquation))
            throw new ArgumentOutOfRangeException(nameof(bsaEquation));
        if (!Enum.IsDefined(bmrEquation))
            throw new ArgumentOutOfRangeException(nameof(bmrEquation));

        ProfileId = profileId;
        HeightM = heightM;
        WeightKg = weightKg;
        BodyFatPct = bodyFatPct;
        AgeYears = ageYears;
        Sex = sex;
        CardiacIndexLPerMinM2 = cardiacIndexLPerMinM2;
        BsaEquation = bsaEquation;
        BmrEquation = bmrEquation;
    }

    public double ComputeTotalBsaM2() => BsaEquation switch
    {
        BsaEquation.DuBois => 0.202 * Math.Pow(WeightKg, 0.425) * Math.Pow(HeightM, 0.725),
        BsaEquation.Takahira => 0.2042 * Math.Pow(WeightKg, 0.425) * Math.Pow(HeightM, 0.725),
        BsaEquation.Fujimoto => 0.1882 * Math.Pow(WeightKg, 0.444) * Math.Pow(HeightM, 0.663),
        _ => 0.202 * Math.Pow(WeightKg, 0.425) * Math.Pow(HeightM, 0.725)
    };
}
