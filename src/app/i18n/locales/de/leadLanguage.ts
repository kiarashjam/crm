import type { leadLanguage as en } from '../en/leadLanguage';
import type { Translation } from '../../catalog';

export const leadLanguage: Translation<typeof en> = {
  'leadLanguage.label': 'Kommunikationssprache',
  'leadLanguage.defaultOption': '{language} (Standard)',
  'leadLanguage.hint': 'E-Mails an die Person gehen in dieser Sprache hinaus: die Begrüssung, Einladungen und, sobald sie Mitglied ist, die E-Mails des Clubs.',
  'leadLanguage.followsWorkspace': 'Noch niemand hat eine gewählt, also gilt die Sprache Ihres Arbeitsbereichs.',
  'leadLanguage.saved': 'Kommunikationssprache gespeichert.',
  'leadLanguage.notSaved': 'Die Sprache wurde nicht gespeichert.',
  'leadLanguage.onlyFr': 'Nur Personen, die Französisch lesen',
  'leadLanguage.onlyEn': 'Nur Personen, die Englisch lesen',
  'leadLanguage.onlyHint': 'Der Brief ist in einer Sprache geschrieben. Senden Sie ihn danach in der anderen Sprache an alle anderen.',
  'leadLanguage.letterIn': 'Brief auf',
  'leadLanguage.otherLanguage': { one: '{count} Lead liest eine andere Sprache', other: '{count} Leads lesen eine andere Sprache' },
  'leadLanguage.welcomeDefault': 'Leads ohne eigene Kommunikationssprache erhalten ihre E-Mails ebenfalls in dieser Sprache.',
  'leadLanguage.webhookField': 'Die Sprache, in der sich die Person angemeldet hat: «fr», «en» oder «de». Cadence schreibt ihr in dieser Sprache; jeder andere Wert wird ignoriert.',
  'leadLanguage.reasonOtherLanguage': 'Liest eine andere Sprache',
};
