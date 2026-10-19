using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DesktopAgent.Appearance;

internal sealed class ThemedDatePicker : DatePicker
{
    public ThemedDatePicker()
    {
        SetResourceReference(StyleProperty,typeof(DatePicker));
        CalendarOpened+=(_,_)=>Dispatcher.InvokeAsync(()=> {
            if(Template.FindName("PART_Popup",this) is Popup {Child:Calendar calendar})ThemeElements.ApplyCalendar(calendar);
        },System.Windows.Threading.DispatcherPriority.Loaded);
    }
}
