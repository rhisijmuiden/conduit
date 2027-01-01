'use strict';

const texts = {
  en: {
    signin_title: 'Server settings', signin_body: 'Run this command on the server and enter the code it shows. The code works once, for 15 minutes.',
    signin_code: 'Code', signin_open: 'Open settings', signout: 'Sign out',
    nav_microsoft: 'Microsoft 365', nav_guide: 'Set up in Entra', nav_info: 'Info',
    ms_title: 'Microsoft 365', ms_body: 'Colleagues sign in with their account from this tenant. Conduit tries the settings on Microsoft before it saves them.',
    ms_name: 'Name of this server', ms_name_hint: 'Colleagues see this name in Conduit.',
    ms_tenant: 'Tenant', ms_tenant_hint: 'A domain name of the tenant, or the tenant id.',
    ms_client: 'Application (client) ID', ms_secret: 'Client secret',
    secret_needed: 'The value of the secret, not its id. "Set up in Entra" shows where you make it.',
    secret_kept: 'A secret is saved. Leave this empty to keep it.', secret_certificate: 'This server signs in with a certificate. A secret is not needed.',
    ms_group: 'Administrator group', ms_group_hint: 'Members see all folders. Only security groups. Type the start of the name, or the object id, and search. You can leave this empty.',
    ms_search: 'Search', ms_group_clear: 'Remove', ms_group_none: 'No security group found.', ms_save: 'Test and save',
    state_ready: 'Set up. Colleagues can sign in.', state_setup: 'Not set up yet. Colleagues cannot sign in.',
    busy: 'Asking Microsoft…', saved: 'Tested and saved. The server uses the new settings.', saved_wait: 'Saved. The server is starting again…',
    guide_title: 'Set up in Entra', guide_body: 'Make one app registration in the tenant. Conduit and this server share it. You need an administrator of the tenant once.',
    guide_link: 'Open app registrations in Entra', copy: 'Copy', copied: 'Copied',
    step_1: 'Make a new app registration, for accounts in this tenant only. Fill in its application (client) ID on the Microsoft 365 page here; the values below then fit.',
    step_2: 'Under "Expose an API", set this Application ID URI and add this scope, for administrators and users.',
    step_3: 'In the manifest, set requestedAccessTokenVersion to 2. Without it every sign-in is refused.',
    step_4: 'Under "API permissions", add these two application permissions of Microsoft Graph, then grant admin consent.',
    step_5: 'Under "Authentication", add the platform "Mobile and desktop applications" with these redirect URIs.',
    step_6: 'Under "Certificates & secrets", make a client secret and enter its value on the Microsoft 365 page here.',
    info_title: 'Info', info_version: 'Version', info_language: 'Language', info_theme: 'Theme', theme_dark: 'Dark', theme_light: 'Light',
    info_updates: 'Updating from this page comes in a later version.',
    e_code_wrong: 'This code is wrong or no longer valid. Make a new one on the server.', e_session_needed: 'Your session has ended. Enter a new code.',
    e_name_invalid: 'Give the server a name of at most 100 characters.', e_tenant_invalid: 'Enter a domain name or an id for the tenant.',
    e_tenant_unknown: 'Microsoft does not know this tenant.', e_client_invalid: 'The application (client) ID is not a valid id.',
    e_secret_missing: 'Enter the client secret.', e_sign_in_failed: 'The server cannot sign in at Microsoft. Check the tenant, the application ID and the secret.',
    e_permission_missing: 'The app registration misses a permission, or admin consent for it:', e_group_unknown: 'This group does not exist in the tenant.',
    e_group_not_security: 'This is not a security group. Users can make and join other groups themselves, so choose a security group.',
    e_group_not_chosen: 'Search for the administrator group and click it in the results, or empty the field.',
    e_graph_refused: 'Microsoft Graph refused the question. Status:', e_microsoft_unreachable: 'Microsoft does not answer. Check the internet connection of the server.',
    e_set_elsewhere: 'This setting is fixed on the server by an environment variable:', e_file_not_writable: 'The server cannot write its settings file. Check the rights on it.',
    e_database_unavailable: 'The database does not answer.', e_offline: 'The server does not answer.', e_other: 'Something went wrong. Look in the log of the server.',
  },
  nl: {
    signin_title: 'Serverinstellingen', signin_body: 'Voer deze opdracht uit op de server en vul de code in die je ziet. De code werkt één keer, 15 minuten lang.',
    signin_code: 'Code', signin_open: 'Instellingen openen', signout: 'Afmelden',
    nav_microsoft: 'Microsoft 365', nav_guide: 'Instellen in Entra', nav_info: 'Info',
    ms_title: 'Microsoft 365', ms_body: 'Collega\'s melden zich aan met hun account uit deze tenant. Conduit probeert de instellingen uit bij Microsoft voordat ze worden opgeslagen.',
    ms_name: 'Naam van deze server', ms_name_hint: 'Collega\'s zien deze naam in Conduit.',
    ms_tenant: 'Tenant', ms_tenant_hint: 'Een domeinnaam van de tenant, of de tenant-id.',
    ms_client: 'Toepassings-id (client)', ms_secret: 'Clientgeheim',
    secret_needed: 'De waarde van het geheim, niet de id. Bij "Instellen in Entra" staat waar je het maakt.',
    secret_kept: 'Er is een geheim opgeslagen. Laat dit leeg om het te houden.', secret_certificate: 'Deze server meldt zich aan met een certificaat. Een geheim is niet nodig.',
    ms_group: 'Beheerdersgroep', ms_group_hint: 'Leden zien alle mappen. Alleen beveiligingsgroepen. Typ het begin van de naam, of de object-id, en zoek. Je mag dit leeg laten.',
    ms_search: 'Zoeken', ms_group_clear: 'Weghalen', ms_group_none: 'Geen beveiligingsgroep gevonden.', ms_save: 'Testen en opslaan',
    state_ready: 'Ingesteld. Collega\'s kunnen zich aanmelden.', state_setup: 'Nog niet ingesteld. Collega\'s kunnen zich niet aanmelden.',
    busy: 'Even navragen bij Microsoft…', saved: 'Getest en opgeslagen. De server gebruikt de nieuwe instellingen.', saved_wait: 'Opgeslagen. De server start opnieuw…',
    guide_title: 'Instellen in Entra', guide_body: 'Maak één app-registratie in de tenant. Conduit en deze server gebruiken die samen. Je hebt hier één keer een beheerder van de tenant voor nodig.',
    guide_link: 'App-registraties openen in Entra', copy: 'Kopiëren', copied: 'Gekopieerd',
    step_1: 'Maak een nieuwe app-registratie, alleen voor accounts in deze tenant. Vul de toepassings-id (client) hier in op de pagina Microsoft 365; dan kloppen de waarden hieronder.',
    step_2: 'Stel bij "Een API beschikbaar maken" deze URI voor de toepassings-id in en voeg deze scope toe, voor beheerders en gebruikers.',
    step_3: 'Zet in het manifest requestedAccessTokenVersion op 2. Zonder dat wordt elke aanmelding geweigerd.',
    step_4: 'Voeg bij "API-machtigingen" deze twee toepassingsmachtigingen van Microsoft Graph toe en geef daarna beheerderstoestemming.',
    step_5: 'Voeg bij "Verificatie" het platform "Mobiele en desktoptoepassingen" toe met deze omleidings-URI\'s.',
    step_6: 'Maak bij "Certificaten en geheimen" een clientgeheim en vul de waarde hier in op de pagina Microsoft 365.',
    info_title: 'Info', info_version: 'Versie', info_language: 'Taal', info_theme: 'Thema', theme_dark: 'Donker', theme_light: 'Licht',
    info_updates: 'Bijwerken vanaf deze pagina komt in een latere versie.',
    e_code_wrong: 'Deze code klopt niet of is verlopen. Maak een nieuwe op de server.', e_session_needed: 'Je sessie is verlopen. Vul een nieuwe code in.',
    e_name_invalid: 'Geef de server een naam van hooguit 100 tekens.', e_tenant_invalid: 'Vul een domeinnaam of een id in voor de tenant.',
    e_tenant_unknown: 'Microsoft kent deze tenant niet.', e_client_invalid: 'De toepassings-id (client) is geen geldige id.',
    e_secret_missing: 'Vul het clientgeheim in.', e_sign_in_failed: 'De server kan zich niet aanmelden bij Microsoft. Controleer de tenant, de toepassings-id en het geheim.',
    e_permission_missing: 'De app-registratie mist een machtiging, of de beheerderstoestemming daarvoor:', e_group_unknown: 'Deze groep bestaat niet in de tenant.',
    e_group_not_security: 'Dit is geen beveiligingsgroep. Andere groepen kunnen gebruikers zelf maken en er lid van worden, dus kies een beveiligingsgroep.',
    e_group_not_chosen: 'Zoek de beheerdersgroep en klik hem aan in de resultaten, of maak het veld leeg.',
    e_graph_refused: 'Microsoft Graph weigerde de vraag. Status:', e_microsoft_unreachable: 'Microsoft geeft geen antwoord. Controleer de internetverbinding van de server.',
    e_set_elsewhere: 'Deze instelling staat op de server vast in een omgevingsvariabele:', e_file_not_writable: 'De server kan het instellingenbestand niet schrijven. Controleer de rechten.',
    e_database_unavailable: 'De database geeft geen antwoord.', e_offline: 'De server geeft geen antwoord.', e_other: 'Er ging iets mis. Kijk in het logboek van de server.',
  },
};

const $ = id => document.getElementById(id);
let lang = read('lang') === 'nl' ? 'nl' : 'en';
let theme = read('theme') === 'light' ? 'light' : 'dark';
let settings = null;
let group = null;       // { id, name }
const shown = new Map(); // message element -> how to write it again in another language

function read(key) { try { return localStorage.getItem('conduit-' + key); } catch { return null; } }
function keep(key, value) { try { localStorage.setItem('conduit-' + key, value); } catch { /* private window */ } }
const t = key => texts[lang][key] ?? texts[lang].e_other;

class ApiError extends Error {
  constructor(code, detail) { super(code); this.code = code; this.detail = detail; }
}

async function api(method, path, body) {
  let response;
  try {
    response = await fetch('/admin/api' + path, {
      method, credentials: 'same-origin', cache: 'no-store',
      headers: { 'X-Conduit-Admin': '1', ...(body ? { 'Content-Type': 'application/json' } : {}) },
      body: body ? JSON.stringify(body) : undefined,
    });
  } catch {
    throw new ApiError('offline');
  }
  const answer = response.status === 204 ? null : await response.json().catch(() => null);
  if (!response.ok) throw new ApiError(answer?.code ?? 'other', answer?.detail);
  return answer;
}

function say(id, write, good = false) {
  shown.set(id, write);
  $(id).textContent = write ? write() : '';
  $(id).classList.toggle('good', good);
}

function fail(id, error) {
  if (error.code === 'session_needed') { showSignIn(error); return; }
  const known = 'e_' + error.code in texts.en;
  say(id, () => t(known ? 'e_' + error.code : 'e_other') + (known && error.detail ? ' ' + error.detail : ''));
}

function render() {
  document.documentElement.lang = lang;
  document.documentElement.dataset.theme = theme;
  document.querySelectorAll('[data-t]').forEach(e => { e.textContent = t(e.dataset.t); });
  document.querySelectorAll('[data-lang]').forEach(e => e.setAttribute('aria-pressed', e.dataset.lang === lang));
  document.querySelectorAll('[data-mode]').forEach(e => e.setAttribute('aria-pressed', e.dataset.mode === theme));
  for (const [id, write] of shown) $(id).textContent = write ? write() : '';
  $('secret-hint').textContent = t(settings?.hasCertificate ? 'secret_certificate' : settings?.hasSecret ? 'secret_kept' : 'secret_needed');
  renderSteps();
}

function renderSteps() {
  const client = $('client').value.trim() || '<client id>';
  const steps = [
    [], [`api://${client}`, 'access_as_user'], ['"requestedAccessTokenVersion": 2'], ['User.ReadBasic.All', 'GroupMember.Read.All'],
    [`ms-appx-web://Microsoft.AAD.BrokerPlugin/${client}`, 'http://localhost'], [],
  ];
  $('steps').replaceChildren(...steps.map((values, i) => {
    const item = document.createElement('li');
    item.append(t(`step_${i + 1}`), ...values.map(copyLine));
    return item;
  }));
}

function copyLine(value) {
  const line = document.createElement('div');
  line.className = 'copy';
  const code = document.createElement('code');
  code.textContent = value;
  const button = document.createElement('button');
  button.type = 'button';
  button.textContent = t('copy');
  button.setAttribute('aria-label', `${t('copy')}: ${value}`);
  button.addEventListener('click', async () => {
    try { await navigator.clipboard.writeText(value); button.textContent = t('copied'); } catch { getSelection().selectAllChildren(code); }
  });
  line.append(code, button);
  return line;
}

function showPage() {
  const page = ['microsoft', 'guide', 'info'].includes(location.hash.slice(1)) ? location.hash.slice(1) : 'microsoft';
  document.querySelectorAll('section').forEach(s => { s.hidden = s.id !== page; });
  document.querySelectorAll('nav a').forEach(a => {
    if (a.hash === '#' + page) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current');
  });
  scrollTo(0, 0);
}

function showSignIn(error) {
  $('shell').hidden = true;
  $('signin').hidden = false;
  if (error) failSignIn(error); else say('code-message', null);
  $('code').focus();
}
function failSignIn(error) { say('code-message', () => t('e_' + error.code in texts.en ? 'e_' + error.code : 'e_other')); }

function choose(value) {
  group = value;
  $('chosen').hidden = !group;
  $('chosen-name').textContent = group?.name || group?.id || '';
  $('chosen-id').textContent = group?.id ?? '';
  $('groups').hidden = true;
  if (group) $('group').value = '';
}

async function load() {
  settings = await api('GET', '/settings');
  $('signin').hidden = true;
  $('shell').hidden = false;
  $('nav-name').textContent = settings.name;
  $('name').value = settings.name;
  $('tenant').value = settings.tenant ?? '';
  $('client').value = settings.clientId ?? '';
  $('secret').value = '';
  $('version').textContent = settings.version;
  choose(settings.adminGroupId ? { id: settings.adminGroupId, name: settings.adminGroupName } : null);
  say('state', () => t(settings.configured ? 'state_ready' : 'state_setup'), settings.configured);
  render();
  showPage();
}

const entered = () => ({ tenant: $('tenant').value, clientId: $('client').value.trim(), clientSecret: $('secret').value });

async function busy(button, action) {
  if (button.disabled) return;
  button.disabled = true;
  say('settings-message', () => t('busy'), true);
  try { await action(); } catch (e) { if (!(e instanceof ApiError)) throw e; fail('settings-message', e); } finally { button.disabled = false; }
}

$('code-form').addEventListener('submit', async event => {
  event.preventDefault();
  say('code-message', null);
  try {
    await api('POST', '/session', { code: $('code').value });
    $('code').value = '';
    await load();
  } catch (e) { if (!(e instanceof ApiError)) throw e; failSignIn(e); }
});

$('search').addEventListener('click', () => busy($('search'), async () => {
  const found = $('group').value.trim() ? await api('POST', '/groups', { ...entered(), search: $('group').value }) : [];
  say('settings-message', found.length ? null : () => t('ms_group_none'));
  $('groups').replaceChildren(...found.map(g => {
    const button = document.createElement('button');
    button.type = 'button';
    const id = document.createElement('span');   // names are not unique
    id.className = 'mono small';
    id.textContent = g.id;
    button.append(g.name || '?', document.createElement('br'), ...(g.description ? [g.description, document.createElement('br')] : []), id);
    button.addEventListener('click', () => choose(g));
    return button;
  }));
  $('groups').hidden = !found.length;
}));
$('group').addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); $('search').click(); } });
$('clear').addEventListener('click', () => choose(null));
$('client').addEventListener('input', renderSteps);

$('settings-form').addEventListener('submit', event => {
  event.preventDefault();
  busy($('save'), async () => {
    if ($('group').value.trim()) throw new ApiError('group_not_chosen');   // typed, but it would not be saved
    await api('POST', '/settings', { ...entered(), name: $('name').value, adminGroupId: group?.id ?? null });
    say('settings-message', () => t('saved_wait'), true);
    for (let i = 0; ; i++) {   // the web server starts again inside the same process
      await new Promise(done => setTimeout(done, 1000));
      try { await load(); break; } catch (e) { if (e.code !== 'offline' && e.code !== 'other' || i >= 20) throw e; }
    }
    say('settings-message', () => t('saved'), true);
  });
});

$('signout').addEventListener('click', async () => {
  try { await api('DELETE', '/session'); } catch (e) { if (!(e instanceof ApiError)) throw e; }
  showSignIn();
});
document.querySelectorAll('[data-lang]').forEach(b => b.addEventListener('click', () => { lang = b.dataset.lang; keep('lang', lang); render(); }));
document.querySelectorAll('[data-mode]').forEach(b => b.addEventListener('click', () => { theme = b.dataset.mode; keep('theme', theme); render(); }));
addEventListener('hashchange', showPage);

render();
load().catch(e => { if (!(e instanceof ApiError)) throw e; showSignIn(e.code === 'session_needed' ? null : e); });
