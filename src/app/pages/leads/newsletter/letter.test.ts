import { describe, expect, it } from 'vitest';
import {
  NO_IMAGES, buildLetterHtml, defaultWords, imagesFromHtml, inLanguage, isLetterDefault, letterDefaults, letterFrom, parseSavedLetter,
  serialiseSavedLetter, siteOf, subjectDefault, wordsOf, type LetterImages, type SavedLetter,
} from './letter';

const WELCOME = [
  '<img src="https://api.cadencee.ai/api/public/email-images/hero.jpg" width="600" height="500" alt="">',
  '<p>Bonjour {{firstName}},</p>',
  '<img src="https://api.cadencee.ai/api/public/email-images/pool.jpg" width="297" height="230">',
  '<img src="https://api.cadencee.ai/api/public/email-images/salon.jpg" width="213" height="230">',
  '<img src="https://api.cadencee.ai/api/public/email-images/logo.png" width="224" height="42">',
].join('\n');

/** Every image the Invitation has a place for. */
const IMAGES: LetterImages = {
  logo: 'https://img.example/logo.png',
  cover: 'https://img.example/hero.jpg',
  photos: ['https://img.example/pool.jpg', 'https://img.example/reception.jpg'],
  monogram: 'https://img.example/monogram.png',
  qr: 'https://img.example/qr.png',
};

const count = (html: string, part: string) => html.split(part).length - 1;
const BOOKING = 'href="{{bookingUrl}}"';

describe('the invitation, in the designer’s Invitation', () => {
  it('takes the welcome letter’s cover and two photos, and its light logo for the green footer', () => {
    expect(imagesFromHtml(WELCOME)).toEqual({
      logo: null,
      cover: 'https://api.cadencee.ai/api/public/email-images/hero.jpg',
      photos: [
        'https://api.cadencee.ai/api/public/email-images/pool.jpg',
        'https://api.cadencee.ai/api/public/email-images/salon.jpg',
      ],
      // A light logo: on the header's cream it would not show.
      monogram: 'https://api.cadencee.ai/api/public/email-images/logo.png',
      qr: null,
    });
    expect(imagesFromHtml('<p>No images</p>')).toEqual(NO_IMAGES);
    expect(imagesFromHtml(null)).toEqual(NO_IMAGES);
    // One embedded in the HTML reaches nobody: it is not taken.
    expect(imagesFromHtml('<img src="data:image/png;base64,AAAA">').cover).toBeNull();
  });

  it('says what the designer wrote, in English, with the club’s name for the server to fill in', () => {
    const html = buildLetterHtml(letterDefaults('en', IMAGES), 'en', 'pavillon46.ch');
    expect(html).toContain('<html lang="en" xmlns="http://www.w3.org/1999/xhtml" xmlns:v="urn:schemas-microsoft-com:vml" xmlns:o="urn:schemas-microsoft-com:office:office">');
    expect(html).toContain('<title>{{workspace}} is coming.</title>');
    expect(html).toContain('aria-label="{{workspace}} is coming." lang="en"');
    expect(html).toContain('{{workspace}} <em style="font-style:italic;color:#E8846A;">is coming.</em>');
    expect(html).toContain("a new private members' club is taking shape, opening in 2028 — a place devoted to wellness");
    expect(html).toContain('>Before the new year</span>');
    expect(html).toContain('>Founding membership</td>');
    // The lavender words follow on the same line, and wrap where they will.
    expect(html).toContain('The founding circle is <em style="font-style:italic;color:#9C8EB9;">almost complete.</em>');
    expect(html).toContain('A small number of founding places remain.');
    for (const point of ['Limited places', 'Founding rates', 'Founding member benefits']) expect(html).toContain(`&#10022;</span> ${point}</div>`);
    expect(html).toContain('Meet our team for a private conversation, discover the club and become a founding member.');
    expect(html).toContain('>Book a meeting</a>');
    expect(html).toContain('>Scan to book</div>');
    expect(html).toContain('We look forward to meeting you and telling you more about this exciting project.');
    expect(html).toContain('— The {{workspace}} team');
    // The footer's lines, the site after the last, then why they receive it, as typed.
    expect(html).toContain(
      '{{workspace}} · La Croix-sur-Lutry · Vaud, Switzerland<br>Operated by BonApp Group SA &middot; '
      + '<a href="https://pavillon46.ch" target="_blank" style="color:#C0C3BC;text-decoration:none;">pavillon46.ch</a></div>',
    );
    expect(html).toContain('>You are receiving this email because you signed up on pavillon46.ch.</div>');
    expect(subjectDefault('en')).toBe('{{workspace}} is coming.');
  });

  it('says it in French, with the block’s title on two lines and the caption on two', () => {
    const html = buildLetterHtml(letterDefaults('fr', IMAGES), 'fr', 'pavillon46.ch');
    expect(html).toContain('<html lang="fr" ');
    expect(html).toContain('<title>Le {{workspace}} arrive.</title>');
    expect(html).toContain('Le {{workspace}} <em style="font-style:italic;color:#E8846A;">arrive.</em>');
    expect(html).toContain('>Club privé</td>');
    // The space before the colon does not break.
    expect(html).toContain('avec une ouverture prévue en 2028 : un lieu dédié au bien-être, aux belles rencontres et à l’art de vivre.');
    expect(html).toContain('>Avant le nouvel an</span>');
    expect(html).toContain('>Devenir membre fondateur</td>');
    expect(html).toContain('Le cercle fondateur<br><em style="font-style:italic;color:#9C8EB9;">est presque complet.</em>');
    expect(html).toContain('avant la hausse des tarifs d’adhésion prévue en début d’année.');
    for (const point of ['Places limitées', 'Tarifs fondateurs', 'Avantages exclusifs']) expect(html).toContain(`&#10022;</span> ${point}</div>`);
    expect(html).toContain('Rencontrez notre équipe pour une présentation personnalisée, découvrez le club et devenez membre fondateur.');
    expect(html).toContain('>Prendre rendez-vous</a>');
    expect(html).toContain('>Scannez pour<br>réserver</div>');
    expect(html).toContain('Au plaisir de vous rencontrer et de vous en dire davantage sur ce projet passionnant.');
    expect(html).toContain('— L’équipe {{workspace}}');
    expect(html).toContain('{{workspace}} · La Croix-sur-Lutry · Vaud, Suisse<br>Exploité par BonApp Group SA &middot; <a href="https://pavillon46.ch"');
    expect(html).toContain('>Vous recevez cet e‑mail à la suite de votre inscription sur pavillon46.ch.</div>');
    expect(html).toContain('alt="Code QR : scannez pour prendre rendez-vous"');
    expect(subjectDefault('fr')).toBe('Le {{workspace}} arrive.');
  });

  it('sets the small capitals itself, so an accent typed is an accent shown', () => {
    const html = buildLetterHtml(letterDefaults('fr', IMAGES), 'fr');
    for (const label of ['Club privé', 'Avant le nouvel an', 'Devenir membre fondateur', 'Prendre rendez-vous', 'Scannez pour<br>réserver']) {
      expect(html).toMatch(new RegExp(`text-transform:uppercase;[^"]*"[^>]*>(<span[^>]*>)?${label}<`));
    }
    expect(html).not.toContain('CLUB PRIV');
  });

  it('sends the button and the QR code to each lead’s own booking link, and leaves the unsubscribe line to the server', () => {
    const html = buildLetterHtml(letterDefaults('en', IMAGES), 'en', 'pavillon46.ch');
    expect(count(html, BOOKING)).toBe(2);
    expect(html).toMatch(/<a href="\{\{bookingUrl\}\}" target="_blank" style="display:block;width:223px;[^"]*">Book a meeting<\/a>/);
    expect(html).toContain(`<a ${BOOKING} target="_blank" style="text-decoration:none;"><img src="https://img.example/qr.png" width="92" height="92"`);
    expect(html).not.toContain('#BOOKING_URL');
    expect(html).not.toMatch(/MANAGE_PREFERENCES|UNSUBSCRIBE|Manage preferences|Unsubscribe/i);
    expect(buildLetterHtml(letterDefaults('fr', IMAGES), 'fr', 'pavillon46.ch')).not.toMatch(/préférences|désinscrire/i);
  });

  it('keeps what the designer wrote for Outlook and for a phone', () => {
    const html = buildLetterHtml(letterDefaults('en', IMAGES), 'en');
    expect(html).toContain('<!--[if mso]>\n<noscript><xml><o:OfficeDocumentSettings><o:AllowPNG/><o:PixelsPerInch>96</o:PixelsPerInch></o:OfficeDocumentSettings></xml></noscript>');
    expect(html).toContain("<style>td, th, div, p, a, span, em { font-family: Garamond, 'Times New Roman', serif !important; }</style>\n<![endif]-->");
    expect(html).toContain('<!--[if !mso]><!-->\n<link href="https://fonts.googleapis.com/css2?family=Cormorant+Garamond');
    // The card, the three points and the button with its QR code: each in a table of its own for Outlook.
    expect(html).toContain('<!--[if mso]><table role="presentation" width="600" align="center" cellpadding="0" cellspacing="0" border="0"><tr><td><![endif]-->');
    expect(count(html, '<!--[if mso]></td><td style="padding:0 13px;"><![endif]-->')).toBe(2);
    expect(count(html, '<!--[if mso]></td><td valign="middle" style="padding:0 13px;"><![endif]-->')).toBe(1);
    expect(count(html, '<!--[if mso]></td></tr></table><![endif]-->')).toBe(3);
    // Every one opened is closed (the one more is the web font's, for everything but Outlook).
    expect(count(html, '<![endif]-->')).toBe(count(html, '<!--[if mso]>') + 1);
    expect(html).toContain('@media screen and (max-width: 620px)');
    expect(html).toContain('.qr-col     { display: none !important; }');
    expect(html).toContain('<meta name="supported-color-schemes" content="light only">');
    // The preview line, and the blanks that keep the letter's first words out of the inbox's line.
    expect(html).toContain(`The founding circle is almost complete.${'&#8199;&#847;'.repeat(16)}</div>`);
    expect(html.trimEnd().endsWith('</body>\n</html>')).toBe(true);
  });

  it('places each image at the designer’s width and lets its height follow', () => {
    const html = buildLetterHtml(letterDefaults('en', IMAGES), 'en');
    expect(html).toContain('<img src="https://img.example/logo.png" width="304" alt="{{workspace}}" style="display:block;width:304px;max-width:100%;height:auto;');
    expect(html).toContain('<img src="https://img.example/hero.jpg" width="560" alt="" class="fluid" style="display:block;width:560px;max-width:100%;height:auto;');
    expect(html).toContain('<img src="https://img.example/pool.jpg" width="275" alt="" class="fluid" style="display:block;width:275px;max-width:100%;height:auto;');
    expect(html).toContain('<img src="https://img.example/reception.jpg" width="275" alt=""');
    expect(html).toContain('<img src="https://img.example/monogram.png" width="62" alt="{{workspace}}" style="display:block;width:62px;height:auto;');
    // Only the QR code, a square, has a height written.
    expect(count(html, ' height="92"')).toBe(1);
    expect(html.match(/<img\b[^>]*>/g)?.filter((tag) => /\sheight="/.test(tag))).toHaveLength(1);

    // One photo alone spans the card, as the cover does.
    const one = buildLetterHtml(letterDefaults('en', { ...IMAGES, photos: ['https://img.example/pool.jpg'] }), 'en');
    expect(one).toContain('<img src="https://img.example/pool.jpg" width="560" alt="" class="fluid"');
    expect(one).not.toContain('class="col"');
  });

  it('stands without its images: the workspace’s name for the logo and the monogram, no QR column, the button in the middle', () => {
    const bare = buildLetterHtml(letterDefaults('en'), 'en');
    expect(bare).not.toContain('<img');
    // The name where the logo would be, in spaced green capitals; and in the footer, in light ones.
    expect(bare).toMatch(/letter-spacing:7px;text-transform:uppercase;color:#2C5545;[^"]*">\{\{workspace\}\}<\/td>/);
    expect(bare).toMatch(/letter-spacing:4px;text-transform:uppercase;color:#F5F0EA;[^"]*">\{\{workspace\}\}<\/div>/);
    // No QR code: neither its column, nor its caption, nor the cell Outlook would give it.
    expect(bare).not.toContain('class="qr-col"');
    expect(bare).not.toContain('Scan to book');
    expect(bare).not.toContain('<!--[if mso]></td><td valign="middle" style="padding:0 13px;"><![endif]-->');
    expect(count(bare, BOOKING)).toBe(1);
    expect(bare).toContain('<tr><td align="center" style="padding-top:23.7px;font-size:0;line-height:0;">');
    expect(count(bare, '<![endif]-->')).toBe(count(bare, '<!--[if mso]>') + 1);
  });

  it('leaves out what is empty: the badge, and any word’s row', () => {
    const full = buildLetterHtml(letterDefaults('en', IMAGES), 'en');
    expect(full).toContain('<!-- ===== BADGE');
    expect(full).toContain('padding:33px 38px 43px 38px;');

    // Without a badge the green block starts with a plain edge.
    const plain = buildLetterHtml({ ...letterDefaults('en', IMAGES), badge: '  ' }, 'en');
    expect(plain).not.toContain('<!-- ===== BADGE');
    expect(plain).not.toContain('width="196"');
    expect(plain).toContain('class="px-green"');
    expect(plain).toContain('padding:43px 38px 43px 38px;');

    const short = buildLetterHtml(
      { ...letterDefaults('en', IMAGES), preheader: '', kicker: '', message: '', boxText: '', points: 'Only one\n\n', qrCaption: '', signature: '', footerNote: '' },
      'en',
      'pavillon46.ch',
    );
    expect(short).not.toContain('display:none;font-size:1px');
    expect(short).not.toContain('letter-spacing:2.65px');
    expect(short).not.toContain('class="px-intro"');
    expect(short).not.toContain('padding-top:16.75px');
    expect(count(short, '&#10022;')).toBe(1);
    expect(short).toContain('class="qr-col"');
    expect(short).not.toContain('Scan to book');
    expect(short).not.toContain('font-size:19px');
    expect(short).not.toContain('You are receiving');

    // At most three points; a fourth line is not a fourth point.
    expect(count(buildLetterHtml({ ...letterDefaults('en'), points: 'One\nTwo\nThree\nFour' }, 'en'), '&#10022;')).toBe(3);

    // Nothing to say in the green block: no block, and no badge on nothing.
    const none = buildLetterHtml(
      { ...letterDefaults('en'), boxKicker: '', boxTitle: '', boxAccent: '', boxText: '', points: '', meet: '', button: '' },
      'en',
    );
    expect(none).not.toContain('class="px-green"');
    expect(none).not.toContain('Before the new year');
    expect(none).not.toContain(BOOKING);
  });

  it('writes what is typed as text, never as HTML, and takes only web images', () => {
    const html = buildLetterHtml(
      {
        ...letterDefaults('en'),
        preheader: 'Hello <b>you</b>',
        title: '<script>alert(1)</script>',
        accent: 'said "now"',
        message: 'A **bold** idea,\non two lines\n\nSecond, for {{firstName|you}}',
        badge: '<img src=x onerror=alert(1)>',
        button: 'Book & meet',
        footer: '<a href="https://evil.example">here</a>',
        images: {
          logo: 'javascript:alert(1)',
          cover: 'data:image/png;base64,AAAA',
          photos: ['file:///etc/passwd', 'https://img.example/ok.jpg" onerror="alert(1)'],
          monogram: '//img.example/protocol-relative.png',
          qr: 'https://img.example/qr.png?size=92&margin=0',
        },
      },
      'en',
    );
    expect(html).not.toContain('<script>');
    expect(html).toContain('&lt;script&gt;alert(1)&lt;/script&gt; <em style="font-style:italic;color:#E8846A;">said &quot;now&quot;</em>');
    // In the page's title and its label too, where a quote would end the attribute.
    expect(html).toContain('<title>&lt;script&gt;alert(1)&lt;/script&gt; said &quot;now&quot;</title>');
    expect(html).toContain('aria-label="&lt;script&gt;alert(1)&lt;/script&gt; said &quot;now&quot;"');
    expect(html).toContain('Hello &lt;b&gt;you&lt;/b&gt;&#8199;');
    expect(html).toContain('A <strong>bold</strong> idea,<br>on two lines</td>');
    // A field typed among the words is left for the server, fallback and all.
    expect(html).toContain('>Second, for {{firstName|you}}</td>');
    expect(html).toContain('&lt;img src=x onerror=alert(1)&gt;');
    expect(html).toContain('>Book &amp; meet</a>');
    expect(html).toContain('&lt;a href=&quot;https://evil.example&quot;&gt;here&lt;/a&gt;');
    expect(html).not.toContain('javascript:');
    expect(html).not.toContain('data:image');
    expect(html).not.toContain('file:');
    expect(html).not.toContain('protocol-relative');
    expect(html).not.toContain('onerror="');
    // The one web image, its address written as an attribute takes it.
    expect(html.match(/<img\b/g)).toHaveLength(1);
    expect(html).toContain('<img src="https://img.example/qr.png?size=92&amp;margin=0" width="92"');
  });

  it('changes language without losing its images', () => {
    const fr = letterDefaults('fr', IMAGES);
    expect(isLetterDefault(fr, 'fr')).toBe(true);
    expect(isLetterDefault(fr, 'en')).toBe(false);
    const en = inLanguage(fr, 'en');
    expect(en.button).toBe('Book a meeting');
    expect(en.images).toEqual(IMAGES);
    expect(isLetterDefault(en, 'en')).toBe(true);
    expect(isLetterDefault({ ...fr, message: 'Changed' }, 'fr')).toBe(false);
    // Its images are not its words: other images leave it as it came.
    expect(isLetterDefault({ ...fr, images: NO_IMAGES }, 'fr')).toBe(true);
  });

  it('names the site of the booking page', () => {
    expect(siteOf('https://www.pavillon46.ch/rendez-vous')).toBe('pavillon46.ch');
    expect(siteOf('not a url')).toBeNull();
    expect(siteOf(null)).toBeNull();
    // No site known: the footer's lines stand alone, with no link and no dot left hanging.
    const html = buildLetterHtml(letterDefaults('en'), 'en');
    expect(html).toContain('Operated by BonApp Group SA</div>');
    expect(html).not.toContain('&middot;');
  });
});

describe('the invitation a workspace saves', () => {
  const saved: SavedLetter = {
    images: IMAGES,
    fr: { ...defaultWords('fr'), subject: 'Votre invitation, {{firstName}}', badge: '', boxTitle: 'Le cercle\n' },
    en: { ...defaultWords('en'), subject: 'Your invitation', button: 'Reserve a visit' },
  };

  it('is written as one JSON object: its version, its images, and each language’s subject and words', () => {
    const written = JSON.parse(serialiseSavedLetter(saved)) as Record<string, Record<string, unknown>>;
    expect(Object.keys(written)).toEqual(['v', 'images', 'fr', 'en']);
    expect(written.v).toBe(2);
    expect(written.images).toEqual(IMAGES);
    expect(written.en).toEqual({ ...defaultWords('en'), subject: 'Your invitation', button: 'Reserve a visit' });
    // Every word of the letter, and its subject, in each language; the images once, for both.
    expect(Object.keys(written.fr!).sort()).toEqual([...Object.keys(letterDefaults('fr')).filter((key) => key !== 'images'), 'subject'].sort());
    expect(written.fr).not.toHaveProperty('images');
  });

  it('reads back as it was written, an emptied word and a line break included', () => {
    const read = parseSavedLetter(serialiseSavedLetter(saved));
    expect(read).toEqual(saved);
    expect(read?.fr.badge).toBe('');
    expect(read?.fr.boxTitle).toBe('Le cercle\n');
    // A letter built from it is the letter saved, in either language.
    const fr = letterFrom(read!, 'fr');
    expect(wordsOf(fr, read!.fr.subject)).toEqual(saved.fr);
    expect(fr.images).toEqual(IMAGES);
    expect(letterFrom(read!, 'en').button).toBe('Reserve a visit');
    // With other images when they are given: the ones on screen, at a change of language.
    expect(letterFrom(read!, 'en', NO_IMAGES).images).toEqual(NO_IMAGES);
  });

  it('reads as none what is not a saved letter of this shape', () => {
    expect(parseSavedLetter(null)).toBeNull();
    expect(parseSavedLetter(undefined)).toBeNull();
    expect(parseSavedLetter('')).toBeNull();
    expect(parseSavedLetter('not json {')).toBeNull();
    expect(parseSavedLetter('"a string"')).toBeNull();
    expect(parseSavedLetter('[1, 2]')).toBeNull();
    expect(parseSavedLetter('null')).toBeNull();
    // Another version is another shape.
    expect(parseSavedLetter(JSON.stringify({ ...JSON.parse(serialiseSavedLetter(saved)), v: 1 }))).toBeNull();
    expect(parseSavedLetter(JSON.stringify({ ...JSON.parse(serialiseSavedLetter(saved)), v: 3 }))).toBeNull();
    expect(parseSavedLetter(JSON.stringify({ images: IMAGES, fr: saved.fr, en: saved.en }))).toBeNull();
  });

  it('fills what is missing or of the wrong type with that language’s own words', () => {
    const read = parseSavedLetter(JSON.stringify({
      v: 2,
      images: { logo: 42, cover: 'https://img.example/hero.jpg', photos: 'https://img.example/pool.jpg', qr: null },
      fr: { subject: 7, title: 'Bienvenue', badge: null, points: ['a', 'b'], unknown: 'ignored' },
      en: 'not an object',
    }));
    expect(read).not.toBeNull();
    expect(read!.fr).toEqual({ ...defaultWords('fr'), title: 'Bienvenue' });
    expect(read!.fr.subject).toBe(subjectDefault('fr'));
    expect(read!.fr).not.toHaveProperty('unknown');
    expect(read!.en).toEqual(defaultWords('en'));
    expect(read!.images).toEqual({ logo: null, cover: 'https://img.example/hero.jpg', photos: [], monogram: null, qr: null });

    // Only its version: the letter as it comes, without images.
    expect(parseSavedLetter('{"v":2}')).toEqual({ images: NO_IMAGES, fr: defaultWords('fr'), en: defaultWords('en') });
  });

  it('keeps only web images, and two photos at most', () => {
    const read = parseSavedLetter(JSON.stringify({
      v: 2,
      images: {
        logo: 'javascript:alert(1)',
        cover: '  https://img.example/hero.jpg  ',
        photos: ['https://img.example/1.jpg', 3, 'data:image/png;base64,AAAA', 'https://img.example/2.jpg', 'https://img.example/3.jpg'],
        monogram: 'http://localhost:5000/api/public/email-images/m.png',
        qr: 'file:///tmp/qr.png',
      },
    }));
    expect(read!.images).toEqual({
      logo: null,
      cover: 'https://img.example/hero.jpg',
      photos: ['https://img.example/1.jpg', 'https://img.example/2.jpg'],
      monogram: 'http://localhost:5000/api/public/email-images/m.png',
      qr: null,
    });
  });
});
