using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Tests.Support;

namespace TaskPlanner.Core.Tests.Calendar;

[TestClass]
public class AllDayDatesTests
{
    [TestMethod]
    public void Floating_date_at_utc_midnight_keeps_its_date()
        => Assert.AreEqual(new DateTime(2026, 11, 18), AllDayDates.ToLocalDate(Utc.At(2026, 11, 18), Zones.NewYork));

    [TestMethod]
    public void Local_midnight_expressed_in_utc_maps_to_its_local_date_in_winter()
        => Assert.AreEqual(new DateTime(2026, 11, 18), AllDayDates.ToLocalDate(Utc.At(2026, 11, 18, 5), Zones.NewYork));

    [TestMethod]
    public void Local_midnight_expressed_in_utc_maps_to_its_local_date_in_summer()
        => Assert.AreEqual(new DateTime(2026, 7, 4), AllDayDates.ToLocalDate(Utc.At(2026, 7, 4, 4), Zones.NewYork));

    [TestMethod]
    public void Midnight_from_a_zone_east_of_utc_rounds_to_the_nearest_date()
        => Assert.AreEqual(new DateTime(2026, 11, 19), AllDayDates.ToLocalDate(Utc.At(2026, 11, 18, 23), Zones.NewYork));
}
