using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Iris;

public sealed partial class LoginPage : Page
{
    public LoginPage()
    {
        InitializeComponent();
        if (Immich.Remembered() is not { } last) return;
        // La session a expiré : tout est déjà rempli, sauf le mot de passe.
        (HomeBox.Text, PublicBox.Text, EmailBox.Text) = last;
        Welcome.Text = Tr("Reconnecte-toi", "Sign in again");
        Intro.Visibility = Visibility.Collapsed;
        Expired.Message = Tr("Retape ton mot de passe pour continuer.", "Type your password again to continue.") + (Uploader.HasPending ? Tr(" Les photos en attente partiront ensuite.", " Waiting photos will be uploaded afterwards.") : "");
        Expired.IsOpen = true;
        Loaded += (_, _) => PasswordBox.Focus(FocusState.Programmatic);
    }

    // Entrée, depuis n'importe quel champ : se connecter, ou aller d'abord au premier champ encore vide.
    void OnFieldKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || !LoginButton.IsEnabled) return;
        e.Handled = true;
        Control? empty = HomeBox.Text.Trim().Length == 0 && PublicBox.Text.Trim().Length == 0 ? HomeBox
            : EmailBox.Text.Trim().Length == 0 ? EmailBox
            : PasswordBox.Password.Length == 0 ? PasswordBox : null;
        if (empty is null || ReferenceEquals(empty, sender)) OnLogin(sender, e); // déjà dans le champ vide : le message dit ce qui manque
        else { Error.IsOpen = false; empty.Focus(FocusState.Keyboard); }
    }

    async void OnLogin(object sender, RoutedEventArgs e)
    {
        Error.IsOpen = false;
        string?[] typed = [Adresse.Clean(HomeBox.Text), Adresse.Clean(PublicBox.Text)];
        var urls = typed.OfType<string>().Distinct().ToArray();
        if (urls.Length == 0) { Show(Tr("Indique l'adresse de ton serveur Immich.", "Enter the address of your Immich server.")); return; }
        if (EmailBox.Text.Trim().Length == 0 || PasswordBox.Password.Length == 0) { Show(Tr("Indique ton e-mail et ton mot de passe.", "Enter your email and password.")); return; }

        LoginButton.IsEnabled = false;
        Busy.IsActive = true;
        try
        {
            // En http sur un réseau inconnu : on demande avant ; « non » laisse essayer l'autre adresse.
            foreach (var url in urls)
                if (await Dialogs.TrustAsync(url)) break;
            var api = await Immich.LoginAsync(urls, EmailBox.Text.Trim(), PasswordBox.Password);
            Frame.Navigate(typeof(LibraryPage), api);
        }
        catch (IrisException ex) { Show(ex.Message); }
        catch (Exception ex) { Show(Tr("Connexion impossible. ", "Couldn't sign in. ") + Erreur.Text(ex)); }
        finally { LoginButton.IsEnabled = true; Busy.IsActive = false; }
    }

    void Show(string message)
    {
        Error.Message = message;
        Error.IsOpen = true;
        Error.UpdateLayout();
        Error.StartBringIntoView(); // petite fenêtre : le message est peut-être plus bas
    }
}
