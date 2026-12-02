# 08 Benutzerhandbuch (Vorschau 1.0.0-preview.1)

Tavi ist ein schwebendes Dock für Windows 11 x64. Es startet Programme, Dateien, Ordner und Weblinks, organisiert sie in Gruppen und ordnet Einträge auf Wunsch einem nativen virtuellen Desktop zu. Tavi arbeitet ohne Administratorrechte und ohne Konto.

## Installation und Start

1. `release\Tavi.exe` starten. Das ist eine einzelne, selbstenthaltende Datei. Die SHA256-Prüfsumme steht in `Tavi.exe.sha256` daneben.
2. Alternativ installiert `installer\bin\Release\Tavi_v<Version>.msi` Tavi nach `C:\Program Files\niel-tech\Tavi` und legt eine Startmenü-Verknüpfung an. Die Installation gilt für den ganzen PC und fragt deshalb nach erhöhten Rechten. Tavi selbst läuft danach ohne Administratorrechte.
3. Windows kann bei einer nicht signierten Datei eine SmartScreen-Warnung zeigen; die Prüfsumme sollte vorher kontrolliert werden.
4. Tavi legt sein Symbol im Infobereich der Taskleiste ab und zeigt das Dock. Eine zweite Instanz beendet sich sofort und holt die Einstellungen der laufenden Instanz nach vorn.
5. Tavi kann sich bei der Anmeldung selbst starten (Einstellungen > Autostart, standardmäßig aus). Der Schalter legt die Verknüpfung `Tavi.lnk` im Startordner Ihres Windows-Kontos an; er braucht keine Administratorrechte. Nach Abmelden, Neustart oder Herunterfahren und erneutem Einschalten startet Windows Tavi dann verzögert: Tavi wartet, bis die Taskleiste da ist, hält danach fünf Sekunden Abstand und zeigt dann still nur das Dock, ohne die Einstellungen zu öffnen. Der Eintrag gilt nur für diesen Rechner und wird weder exportiert noch durch einen Import angelegt. Tavi legt ihn nie ohne Ihr Zutun an und stellt ihn nicht wieder her, wenn Sie oder Windows ihn entfernt oder in den Autostart-Apps von Windows ausgeschaltet haben. Wurde Tavi verschoben, zeigt die Seite „Reparieren“ an. Eine fremde Datei namens `Tavi.lnk` im Startordner ändert Tavi nie; die Seite meldet sie als Konflikt. Die Funktion ist nur für die Datei `Tavi.exe` auf einem lokalen Laufwerk verfügbar.

Die Einstellungen liegen unter `%LOCALAPPDATA%\Tavi`, die Protokolle im Unterordner `logs`. Die Protokolle enthalten die Nachrichtenvorlage, Ausnahmetyp und Fehlercode sowie Zahlen und Zustandswerte wie Startweg, Ergebnis und Windows-Fehlercode. Texte wie Pfade, Namen oder Fenstertitel werden als `(redacted)` geschrieben.

## Das Dock

- Das Dock erscheint mittig am unteren Bildschirmrand, über der Taskleiste. Am linken oder rechten Rand des Docks blendet sich beim Überfahren ein Pfeil knapp außerhalb der Leiste ein; ein Klick heftet das Dock an diese Bildschirmseite. Die Symbole stehen dann untereinander und das Dock ist senkrecht zentriert. Menüs, Gruppen und Hinweise öffnen sich zur Bildschirmmitte hin. Am unteren Rand eines seitlichen Docks führt ein Pfeil nach unten zurück. Es ist ein freistehender Balken; die Fläche daneben bleibt bedienbar. Beim Überfahren eines Symbols erscheint dessen Titel mit Abstand zur Bildschirmmitte hin. Der Name des aktiven Arbeitsbereichs steht dauerhaft am linken Bildschirmrand auf Höhe des Docks. Liegt das Dock links, steht der Name in der linken unteren Ecke; liegt es rechts, in der rechten unteren Ecke.
- Ein Klick auf einen Eintrag startet ihn. Gruppen öffnen ein Popup mit Kacheln; ein Klick auf eine Kachel startet genau dieses Element.
- Standardmäßig zeigt das Dock links das „Global“-Symbol (Weltkugel); weitere Arbeitsbereiche lassen sich in den Einstellungen ins Dock legen. Ein Klick wechselt dorthin, ein Rechtsklick auf Global öffnet das Arbeitsbereichs-Menü. Global gilt auf jedem Desktop.
- Das Kontextmenü eines Eintrags bietet Starten, Öffnen, Bearbeiten, Verschieben nach, Kopieren nach und Entfernen aus Tavi. „Als anderer Benutzer“ fragt danach, ob das Programm zusätzlich als Administrator starten soll; Windows zeigt dann die Zustimmung für dieses Konto. Entfernen verändert nie die Datei oder das Programm selbst. Ein bereits geöffnetes Programm mit Administratorrechten lässt sich aus Tavi nicht in den Vordergrund holen, weil Windows das einem normalen Programm verbietet; wählen Sie es dann in der Taskleiste oder mit Alt+Tab aus.
- Tastenkürzel: `Strg+Alt+D` öffnet das Dock als Tastaturmenü, `Strg+Alt+T` öffnet die Einstellungen. Belegt ein anderes Programm ein Kürzel, nutzen Sie das Tray-Symbol.
- Das Tray-Menü enthält Dock-Menü, Einstellungen, Dock anzeigen, Sicherung wiederherstellen, Protokollordner und „Tavi beenden“.

Im Modus „Ergänzend“ schwebt das Dock über der Taskleiste. Im Modus „Primär“ ist die Windows-Taskleiste ausgeblendet, und das Dock sitzt unten. Tavi stellt dafür die Taskleiste selbst auf automatisches Ausblenden um; das müssen Sie nicht in den Windows-Einstellungen tun. Beenden Sie Tavi, wechseln Sie in den Modus „Ergänzend“ oder melden Sie sich ab, schaltet Tavi „Taskleiste automatisch ausblenden“ wieder aus, der Haken in den Windows-Einstellungen ist dann entfernt. Das gilt auch, wenn der Haken vor dem Wechsel in den Modus „Primär“ gesetzt war; wer das automatische Ausblenden dauerhaft nutzen möchte, muss es danach selbst wieder einschalten. Das gilt auch, wenn Tavi im Task-Manager beendet wird oder abstürzt: Ein kleiner Hintergrundprozess derselben `Tavi.exe` stellt die Taskleiste dann wieder her. Er gehört bewusst nicht zu Tavis Prozessbaum, damit „Prozessstruktur beenden“ ihn nicht mitnimmt. Werden alle `Tavi.exe` nach Namen beendet oder fällt der Strom aus, holt Tavi die Wiederherstellung beim nächsten Start nach. Links neben den Einstellungen zeigt eine Schaltfläche alle offenen Programme dieses Desktops. Überfahren oder ein Klick öffnet sie als eigenes Menü, zentriert über dem Dock. Ein Rechtsklick auf einen Eintrag öffnet das Systemmenü dieses Programms. Der Modus „Primär“ ist nur auf Windows 11 (Build 22000 oder neuer) mit Taskleiste verfügbar. Sonst ist er deaktiviert, das Dock bleibt im Modus „Ergänzend“, und die Diagnose nennt den Grund. Solange sie ausgeblendet ist und das Dock unten liegt, steht die Systemzeit mit dem Datum in einer Zeile, horizontal zentriert über dem Dock, in einer halb durchsichtigen Fläche und verschwindet, sobald ein Menü, ein Hinweis oder ein Titel darüber erscheint. Ganz links im Dock zeigt ein Windows-Symbol sie: Ein Klick blendet sie ein, ein weiterer Klick blendet sie wieder aus. Tavi schaltet dafür die Einstellung „Taskleiste automatisch ausblenden“ um, solange der Modus aktiv ist, und stellt sie beim Verlassen des Modus, beim Ausblenden des Docks über das Tray und beim Beenden wieder her. Am unteren Bildschirmrand liegt dabei ein unsichtbarer Streifen, der verhindert, dass Windows die Taskleiste beim Hovern einblendet. Dieser Streifen verdeckt die untersten Pixelzeilen des Bildschirms. Der Modus wirkt nur auf dem Bildschirm mit der Taskleiste, auf dem das Dock liegt. Die Option „Bildschirmfläche reservieren“ ist in dieser Version nicht verfügbar.

## Einträge und Gruppen

In den Einstellungen unter „Einträge“ legen Sie Einträge an: Datei oder Programm, Ordner, Weblink oder Gruppe. Gruppen können Einträge aller Arten enthalten, auch weitere Gruppen (maximal 8 Ebenen). Die Reihenfolge lässt sich per Ziehen, Pfeilschaltflächen oder das Menü ändern. Eine Verknüpfung (`.lnk`) wird als diese Datei gespeichert, auch wenn Sie sie in der Dateiauswahl anklicken. Ein normaler Klick führt die Verknüpfung aus, also mit ihren Argumenten, ihrem Arbeitsverzeichnis und ihrer eigenen Einstellung „Als Administrator ausführen“. Die Menüpunkte „Als Administrator“ und „Als anderer Benutzer“ starten dagegen das Zielprogramm der Verknüpfung.

Für Programme und Dateien stehen Startmodus, Argumente, Arbeitsverzeichnis, Symbol und Fensterverhalten zur Verfügung. Ein Klick auf ein Dock-Symbol startet ein geschlossenes Programm, minimiert ein aktives Fenster oder holt ein minimiertes/verdecktes Fenster nach vorn. Sind ein oder mehrere Fenster eines angepinnten Programms offen, zeigt bereits das Überfahren (oder Klicken bei mehreren Fenstern) des Symbols oberhalb des Docks eine Auswahl mit Live-Thumbnails zum einzelnen Ein- und Ausblenden. Jede Fensterkachel (sowohl bei angepinnten als auch bei ungepinnten offenen Fenstern) hat oben rechts ein `×`, mit dem das jeweilige Fenster regulär geschlossen werden kann. Verweilt der Mauszeiger in einer solchen Fensterauswahl (auch in der Liste offener Fenster) kurz auf einem Fenster, zeigt Tavi eine vergrößerte Live-Vorschau dieses Fensters zentriert auf dem Bildschirm, ohne das Fenster zu aktivieren oder zu verschieben. Über das Kontextmenü „Neue Instanz starten“ öffnen Sie bewusst ein weiteres Fenster. Arbeitsbereiche (einschließlich „Global“) können in den Einstellungen unter „Arbeitsbereiche“ ebenfalls ein eigenes Windows-Symbol oder SVG-Icon erhalten und jederzeit auf das Standardsymbol zurückgesetzt werden.

Ein Eintrag mit dem Hinweis „Prüfung erforderlich“ startet erst, wenn Sie ihn über „Prüfen und erlauben“ freigegeben haben.

## Arbeitsbereiche und virtuelle Desktops

Ein Arbeitsbereich ist an einen nativen Windows-Desktop gebunden. Wenn Sie in den Einstellungen einen neuen Arbeitsbereich anlegen, erstellt Tavi direkt einen virtuellen Windows-Desktop mit demselben Namen und verknüpft ihn (sofern die Desktop-Erstellung auf diesem System verfügbar ist). Tavi wechselt nie selbstständig den Desktop und entfernt Desktops nur nach ausdrücklicher Bestätigung.

- Das Entfernen eines Desktops verschiebt dessen Fenster laut Windows auf einen Nachbar-Desktop. Tavi schließt keine Programme.
- Ein Arbeitsbereich, dessen Desktop fehlt, wird als „Desktop existiert nicht mehr“ markiert und kann neu zugeordnet werden.
- Der automatische Start der markierten Einträge eines Arbeitsbereichs ist standardmäßig aus. Er startet die Einträge einzeln, erst nachdem Sie selbst zu diesem Arbeitsbereich gewechselt haben, und lässt sich mit „Start abbrechen“ stoppen.

Die virtuellen Desktops sind nur für Windows 11 Build 22000 validiert. Auf anderen Builds bleibt Tavi mit globalen Einträgen funktionsfähig, die Desktop-Funktionen sind dann deaktiviert und werden entsprechend gemeldet.

## Import und Export

Unter „Import und Export“ exportieren Sie Arbeitsbereiche und Einträge als JSON-Datei. Vor dem Export können Sie Desktop-Zuordnungen und Kontovorschläge weglassen; beides passt nur zu diesem PC bzw. Konto.

Importierte Einträge starten nie automatisch. Programme, Skripte, Verknüpfungen, Dateien und RDP-Einträge werden als „Prüfung erforderlich“ markiert. Sie können beim Import wählen, ob die Datei ergänzt oder Ihre Einstellungen ersetzt werden; beim Ersetzen wird vorher eine Sicherung angelegt.

## Diagnose

Die Seite „Diagnose“ zeigt Windows-Version, erkannte Desktop-Fähigkeiten, Taskleistenstatus und Konfigurationszustand. Der Bericht enthält keine Namen, Pfade oder Fenstertitel und kann kopiert werden.

## Bekannte Einschränkungen dieser Vorschau

- Getestet ist nur Windows 11 Build 22000.2538 (x64, 100 % Skalierung, ein Monitor). Andere Builds und Skalierungen sind nicht freigegeben.
- Start als anderer Benutzer, Start mit Administratorrechten, Netzwerk-only-Anmeldedaten und das Verschieben fremder Fenster sind nicht geprüft oder nicht verfügbar. Der Stand ist in `docs/compatibility.md` mit „NOT RUN“ vermerkt.
- Tavi speichert keine Kennwörter. Jede Anmeldung fragt bei Bedarf neu nach.
