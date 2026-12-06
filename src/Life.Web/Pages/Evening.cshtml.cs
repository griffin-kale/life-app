using Life.Web.Checkins;
using Life.Web.Data;
using Life.Web.Items;
using Life.Web.Security;

namespace Life.Web.Pages;

public sealed class EveningModel(CheckinRepository checkins, TodayRepository today, ItemRepository items, BerlinClock clock) : DayCheckinModel(checkins, today, items, clock)
{
    protected override string Kind => "evening";
}
