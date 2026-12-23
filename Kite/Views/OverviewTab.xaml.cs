using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Kite.ViewModels;

namespace Kite.Views;

public partial class OverviewTab : System.Windows.Controls.UserControl
{
    private MainViewModel? _vm;

    public OverviewTab()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += (_, _) => AttachViewModel();
        TrafficCanvas.SizeChanged += (_, _) => Redraw();
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => AttachViewModel();

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_vm != null) _vm.TrafficSampled -= Redraw;
        _vm = null;
    }

    private void AttachViewModel()
    {
        var vm = DataContext as MainViewModel;
        if (ReferenceEquals(vm, _vm)) return;

        if (_vm != null) _vm.TrafficSampled -= Redraw;
        _vm = vm;
        if (_vm != null) _vm.TrafficSampled += Redraw;
        Redraw();
    }

    /// <summary>按当前画布尺寸把最近 60 个采样点画成上下行两条曲线</summary>
    private void Redraw()
    {
        var width = TrafficCanvas.ActualWidth;
        var height = TrafficCanvas.ActualHeight;

        if (_vm == null || _vm.TrafficSamples.Count < 2 || width < 8 || height < 8)
        {
            DownLine.Points = new PointCollection();
            UpLine.Points = new PointCollection();
            DownArea.Points = new PointCollection();
            return;
        }

        var samples = _vm.TrafficSamples;
        var count = samples.Count;

        long peak = 1024;
        foreach (var s in samples)
        {
            if (s.Up > peak) peak = s.Up;
            if (s.Down > peak) peak = s.Down;
        }

        var down = new PointCollection(count);
        var up = new PointCollection(count);
        var area = new PointCollection(count + 2);

        for (var i = 0; i < count; i++)
        {
            var s = samples[i];
            var x = width * i / (count - 1);
            down.Add(new System.Windows.Point(x, height - height * (double)s.Down / peak));
            up.Add(new System.Windows.Point(x, height - height * (double)s.Up / peak));
            area.Add(new System.Windows.Point(x, height - height * (double)s.Down / peak));
        }

        area.Add(new System.Windows.Point(width, height));
        area.Add(new System.Windows.Point(0, height));

        DownLine.Points = down;
        UpLine.Points = up;
        DownArea.Points = area;
    }
}
