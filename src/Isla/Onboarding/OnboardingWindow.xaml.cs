using System.Windows;

namespace Isla.Onboarding;

public partial class OnboardingWindow : Window
{
    private readonly OnboardingViewModel viewModel;

    public OnboardingWindow(OnboardingViewModel viewModel)
    {
        InitializeComponent();
        this.viewModel = viewModel;
        DataContext = viewModel;
        viewModel.Completed += (_, _) => Close();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (!viewModel.OnboardingCompleted)
        {
            viewModel.FinishCommand.Execute(null);
        }
        else
        {
            Close();
        }
    }
}
