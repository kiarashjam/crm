// Der deutsche Katalog (Schweizer Schreibweise), Schlüssel für Schlüssel aus dem englischen übersetzt.
import { common } from './common';
import { publicPages } from './publicPages';
import { messages } from './messages';
import { signing } from './signing';
import { settings } from './settings';
import { nav } from './nav';
import { members } from './members';
import { portal } from './portal';
import { leadHistory } from './leadHistory';
import { leadLanguage } from './leadLanguage';
import { leadMeetings } from './leadMeetings';
import { leadConversion } from './leadConversion';
import { claude } from './claude';

export const sections = { common, publicPages, messages, signing, settings, nav, members, portal, leadHistory, leadLanguage, leadMeetings, leadConversion, claude };

export const de = { ...common, ...publicPages, ...messages, ...signing, ...settings, ...nav, ...members, ...portal, ...leadHistory, ...leadLanguage, ...leadMeetings, ...leadConversion, ...claude };
