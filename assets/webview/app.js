'use strict';

// ---------- Class colors ----------
var CLASS_COLORS = (window.CLASS_COLORS || {});
var CLASS_NAMES = {
    1: 'Paladino',       2: 'Sacerdote',   3: 'Mago',          4: 'Bárbaro',
    5: 'Ladino',         6: 'Xamã',        7: 'Dançarino',     8: 'Patrulheiro',
    9: 'Druida',        10: 'Cav. Morte', 11: 'Necromante',   12: 'Bruxo',
    13: 'Explorador',   14: 'Caçador',    15: 'Guarda',       16: 'Encantador',
    17: 'Templário',    18: 'Cacique',    19: 'Inv. Feras',   20: 'Ceifeiro'
};
var REDUCE_MOTION = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;

// ---------- IPC ----------
function sendCmd(cmd, args) {
    if (window.chrome && window.chrome.webview) {
        window.chrome.webview.postMessage({ cmd: cmd, args: args || {} });
    } else {
        console.log('[dev-mode] would send', cmd, args);
    }
}

if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener('message', function (e) {
        var msg = e.data;
        if (!msg || !msg.type) return;
        switch (msg.type) {
            case 'leaderboard': renderLeaderboard(msg.rows); break;
            case 'timer':       updateTimer(msg.boutSec); break;
            case 'status':      setStatus(msg.text); break;
            case 'capture':     setCaptureState(msg.state); break;
            case 'area':        setAreaCount(msg); break;
            case 'players':     renderPlayers(msg.roster); break;
            case 'nearby':      renderNearby(msg.people, msg.error); break;
            case 'capture-list': renderCaptureList(msg.items); break;
            case 'toast':        showToast(msg.level, msg.text); break;
        }
    });
}

// ---------- Task 4: hamburger + capture history ----------
function showToast(level, text) {
    var el = document.getElementById('toast');
    if (!el) return;
    el.textContent = text;
    el.className = 'toast toast-' + (level || 'info');
    setTimeout(function () { el.classList.add('hidden'); }, 3500);
}

function openHamburgerMenu() {
    var m = document.getElementById('hamburger-menu');
    if (m) m.classList.remove('hidden');
}
function closeHamburgerMenu() {
    var m = document.getElementById('hamburger-menu');
    if (m) m.classList.add('hidden');
}
function openCaptureHistory() {
    closeHamburgerMenu();
    var ov = document.getElementById('capture-history-overlay');
    if (ov) ov.classList.remove('hidden');
    sendCmd('capture-list');
}
function closeCaptureHistory() {
    var ov = document.getElementById('capture-history-overlay');
    if (ov) ov.classList.add('hidden');
}

function fmtBytes(n) {
    if (n < 1024) return n + ' B';
    if (n < 1024 * 1024) return (n / 1024).toFixed(1) + ' KB';
    if (n < 1024 * 1024 * 1024) return (n / (1024 * 1024)).toFixed(1) + ' MB';
    return (n / (1024 * 1024 * 1024)).toFixed(2) + ' GB';
}
function fmtDate(iso) {
    if (!iso) return '--';
    var d = new Date(iso);
    if (isNaN(d.getTime())) return iso;
    var y = d.getFullYear();
    var m = String(d.getMonth() + 1).padStart(2, '0');
    var day = String(d.getDate()).padStart(2, '0');
    var hh = String(d.getHours()).padStart(2, '0');
    var mm = String(d.getMinutes()).padStart(2, '0');
    return y + '-' + m + '-' + day + ' ' + hh + ':' + mm;
}

function renderCaptureList(items) {
    var tbody = document.getElementById('ch-body');
    if (!tbody) return;
    tbody.innerHTML = '';
    if (!items || items.length === 0) {
        var tr = document.createElement('tr');
        tr.innerHTML = '<td colspan="5" style="text-align:center;padding:24px;color:#808080;">Nenhuma captura encontrada.</td>';
        tbody.appendChild(tr);
        return;
    }
    for (var i = 0; i < items.length; i++) {
        tbody.appendChild(buildCaptureRow(items[i]));
    }
}

function buildCaptureRow(it) {
    var tr = document.createElement('tr');
    if (!it.available) tr.classList.add('unavailable');
    if (it.active) tr.classList.add('active-cap');

    // Name cell (editable) + note (editable, small)
    var tdName = document.createElement('td');
    tdName.className = 'col-ch-name';
    var inpName = document.createElement('input');
    inpName.type = 'text';
    inpName.className = 'ch-name-input';
    inpName.placeholder = 'Sem nome — usar data/hora';
    inpName.value = it.name || '';
    var inpNote = document.createElement('input');
    inpNote.type = 'text';
    inpNote.className = 'ch-note-input';
    inpNote.placeholder = 'Observação (quem, classe, o quê)';
    inpNote.value = it.note || '';
    tdName.appendChild(inpName);
    tdName.appendChild(inpNote);
    if (it.active) {
        var badge = document.createElement('span');
        badge.className = 'ch-active-badge';
        badge.textContent = 'AO VIVO';
        tdName.appendChild(badge);
    }
    tr.appendChild(tdName);

    // File
    var tdFile = document.createElement('td');
    tdFile.className = 'col-ch-file';
    tdFile.textContent = it.fileName;
    if (!it.available) tdFile.title = 'Arquivo não encontrado — meta.json órfã';
    tr.appendChild(tdFile);

    // Date
    var tdDate = document.createElement('td');
    tdDate.className = 'col-ch-date';
    tdDate.textContent = fmtDate(it.createdAt);
    tr.appendChild(tdDate);

    // Size
    var tdSize = document.createElement('td');
    tdSize.className = 'col-ch-size';
    tdSize.textContent = it.sizeBytes > 0 ? fmtBytes(it.sizeBytes) : '--';
    tr.appendChild(tdSize);

    // Actions
    var tdAct = document.createElement('td');
    tdAct.className = 'col-ch-actions';

    var btnSave = document.createElement('button');
    btnSave.className = 'ch-actions-btn';
    btnSave.textContent = 'Salvar';
    btnSave.title = 'Salvar nome + observação (não renomeia o arquivo)';
    btnSave.disabled = !it.available && it.name === inpName.value && it.note === inpNote.value;
    btnSave.onclick = function () {
        sendCmd('capture-set-meta', { path: it.path, name: inpName.value, note: inpNote.value });
    };
    tdAct.appendChild(btnSave);

    var btnRename = document.createElement('button');
    btnRename.className = 'ch-actions-btn';
    btnRename.textContent = 'Renomear arquivo';
    btnRename.title = it.active
        ? 'Não é possível renomear a captura ativa. Pare a captura primeiro.'
        : 'Renomear o arquivo .pcapng no disco (nome atual: ' + it.fileName + ')';
    btnRename.disabled = !it.available || it.active;
    btnRename.onclick = function () {
        var suggest = (inpName.value || '').trim() || it.fileName.replace(/\.pcapng$/i, '');
        var nb = window.prompt('Novo nome de arquivo (extensão .pcapng adicionada automaticamente):', suggest);
        if (!nb) return;
        sendCmd('capture-rename-file', { path: it.path, newBaseName: nb });
    };
    tdAct.appendChild(btnRename);

    var btnOpen = document.createElement('button');
    btnOpen.className = 'ch-actions-btn';
    btnOpen.textContent = 'Abrir na pasta';
    btnOpen.disabled = !it.available;
    btnOpen.onclick = function () {
        sendCmd('capture-open-in-folder', { path: it.path });
    };
    tdAct.appendChild(btnOpen);

    tr.appendChild(tdAct);
    return tr;
}

// Wire up UI events on DOM ready
document.addEventListener('DOMContentLoaded', function () {
    var btnH = document.getElementById('btn-hamburger');
    if (btnH) btnH.addEventListener('click', function (ev) {
        ev.stopPropagation();
        var m = document.getElementById('hamburger-menu');
        if (m.classList.contains('hidden')) openHamburgerMenu();
        else closeHamburgerMenu();
    });
    document.addEventListener('click', function (ev) {
        var m = document.getElementById('hamburger-menu');
        if (m && !m.classList.contains('hidden')) {
            if (!m.contains(ev.target)) closeHamburgerMenu();
        }
    });
    var menu = document.getElementById('hamburger-menu');
    if (menu) menu.addEventListener('click', function (ev) {
        var it = ev.target.closest('.menu-item');
        if (!it) return;
        var action = it.getAttribute('data-action');
        if (action === 'capture-history') openCaptureHistory();
    });
    var btnClose = document.getElementById('ch-close');
    if (btnClose) btnClose.addEventListener('click', closeCaptureHistory);
    var btnRefresh = document.getElementById('ch-refresh');
    if (btnRefresh) btnRefresh.addEventListener('click', function () { sendCmd('capture-list'); });
    var btnOpen = document.getElementById('ch-open-folder');
    if (btnOpen) btnOpen.addEventListener('click', function () { sendCmd('capture-open-folder'); });
    var overlay = document.getElementById('capture-history-overlay');
    if (overlay) overlay.addEventListener('click', function (ev) {
        if (ev.target === overlay) closeCaptureHistory();
    });
    document.addEventListener('keydown', function (ev) {
        if (ev.key === 'Escape') {
            closeCaptureHistory();
            closeHamburgerMenu();
        }
    });
});

// ---------- Formatting ----------
function fmtNumber(n) {
    if (n === null || n === undefined) return '--';
    n = Math.round(n);
    if (n < 1000) return String(n);
    if (n < 10000) return (n / 1000).toFixed(2) + 'K';
    if (n < 1000000) return (n / 1000).toFixed(1) + 'K';
    return (n / 1000000).toFixed(2) + 'M';
}
function fmtDps(n) {
    if (!n || n <= 0) return '--';
    return String(Math.round(n));
}

// ---------- Color helpers ----------
function hexToRgba(hex, a) {
    if (!hex || hex.length < 7) return 'rgba(120,120,120,' + a + ')';
    var r = parseInt(hex.substr(1, 2), 16);
    var g = parseInt(hex.substr(3, 2), 16);
    var b = parseInt(hex.substr(5, 2), 16);
    return 'rgba(' + r + ',' + g + ',' + b + ',' + a + ')';
}
function classColor(classId) {
    if (!classId) return null;
    return CLASS_COLORS[String(classId)] || null;
}

// ---------- Row state ----------
// Map<id, { tr, cells, values, isHealOnly }>
var rowMap = new Map();
var dividerRow = null;
var lastParticipants = [];
var currentRank = 'all';   // 'all' | 'raid' | 'chefe' | 'forte' | 'comum'
function damageFor(r) {
    if (!r) return 0;
    switch (currentRank) {
        case 'raid':  return r.damageRaid  || 0;
        case 'chefe': return r.damageChefe || 0;
        case 'forte': return r.damageForte || 0;
        case 'comum': return r.damageComum || 0;
        default:      return r.damage      || 0;
    }
}

// Persisted setting: show aggregated "Mobs (N)" row. Off by default.
var showMobs = false;
try { showMobs = localStorage.getItem('ws:showMobs') === '1'; } catch (e) {}
function isMobRowId(id) { return id === 'mobs' || id === 'unresolved'; }

// ---------- Filtro por guilda (abas Dano e Na área, cada uma com o seu) ----------
function guildFilter(id, onChange) {
    var sel = document.getElementById(id), lastKey = '';
    var ALL = '*', NONE = '';   // NONE: pessoa sem guilda, ou guilda ainda desconhecida
    function norm(g) { return (g || '').trim(); }
    function update(people) {
        if (document.activeElement === sel) return;   // aberta: refazer a lista fecharia na cara de quem escolhe
        var count = {};
        people.forEach(function (p) { var g = norm(p.guild); count[g] = (count[g] || 0) + 1; });
        var chosen = sel.value || (sel.options.length ? NONE : ALL);
        if (chosen !== ALL && !count[chosen]) count[chosen] = 0;   // a escolhida saiu: continua valendo
        var names = Object.keys(count).filter(function (g) { return g !== NONE; })
            .sort(function (a, b) { return a.localeCompare(b); });
        var list = [[ALL, 'Todas as guildas']].concat(names.map(function (g) { return [g, g + ' (' + count[g] + ')']; }));
        if (NONE in count) list.push([NONE, 'Sem guilda (' + count[NONE] + ')']);
        var key = JSON.stringify(list);
        if (key === lastKey) return;
        lastKey = key;
        sel.innerHTML = '';
        list.forEach(function (o) { sel.add(new Option(o[1], o[0], false, o[0] === chosen)); });
    }
    sel.addEventListener('change', function () { sel.blur(); onChange(); });
    update([]);
    return {
        update: update,
        matches: function (g) { return sel.value === ALL || norm(g) === sel.value; }
    };
}
var lutaGuild = guildFilter('luta-guild', function () { renderLeaderboard(_lastLbRows); });

// ---------- Row DOM factory ----------
var NUM_COLS = [
    { key: 'damage',       cls: 'col-num col-damage sorted' },
    { key: 'received',     cls: 'col-num col-received' },
    { key: 'healingDone',  cls: 'col-num col-heal-done' },
    { key: 'manaSpent',    cls: 'col-num col-mana-spent' },
    { key: 'manaRegen',    cls: 'col-num col-mana-regen' },
    { key: 'dps',          cls: 'col-num col-dps' },
    { key: 'max',          cls: 'col-num col-max' }
];

function createRow() {
    var tr = document.createElement('tr');

    var tdName = document.createElement('td');
    tdName.className = 'col-name';
    var bar = document.createElement('div');
    bar.className = 'dmg-bar';
    var inner = document.createElement('div');
    inner.className = 'name-inner';
    var icon = document.createElement('span');
    icon.className = 'class-icon';
    var nameText = document.createElement('span');
    nameText.className = 'name-text';
    inner.appendChild(icon);
    inner.appendChild(nameText);
    tdName.appendChild(bar);
    tdName.appendChild(inner);
    tr.appendChild(tdName);

    var cells = { bar: bar, icon: icon, nameText: nameText };
    for (var k = 0; k < NEARBY_SLOTS.length + 2; k++) tr.appendChild(document.createElement('td'));   // itens, pet, buffs
    for (var i = 0; i < NUM_COLS.length; i++) {
        var td = document.createElement('td');
        td.className = NUM_COLS[i].cls;
        td.textContent = '--';
        tr.appendChild(td);
        cells[NUM_COLS[i].key] = td;
    }

    return { tr: tr, cells: cells, values: {}, isHealOnly: false };
}

// ---------- Animated numeric updates ----------
function animateNumber(td, from, to, fmt) {
    if (to === null || to === undefined) {
        td.textContent = '--';
        return;
    }
    if (REDUCE_MOTION || from === undefined || from === null || from === to) {
        td.textContent = fmt(to);
        return;
    }
    if (td._raf) cancelAnimationFrame(td._raf);
    var start = performance.now();
    var duration = 450;
    function step(now) {
        var t = Math.min(1, (now - start) / duration);
        var e = 1 - Math.pow(1 - t, 3); // ease-out cubic
        var v = from + (to - from) * e;
        td.textContent = fmt(v);
        if (t < 1) td._raf = requestAnimationFrame(step);
        else td._raf = null;
    }
    td._raf = requestAnimationFrame(step);
}

// ---------- Row update ----------
function updateRow(entry, r, maxDmg, isHealOnly) {
    var tr = entry.tr;
    var cells = entry.cells;
    var values = entry.values;

    // Row classes
    var cls = [];
    if (r.unresolved) cls.push('row-unresolved');
    if (isHealOnly) cls.push('row-outoffight');
    tr.className = cls.join(' ');
    entry.isHealOnly = isHealOnly;

    // Icon (only replace when file actually changed)
    var iconFile = r.classIconFile || '';
    if (r.classId && iconFile) {
        if (values.iconFile !== iconFile) {
            cells.icon.innerHTML = '';
            var img = document.createElement('img');
            img.src = '../class-icons/individual/' + iconFile;
            img.alt = '';
            cells.icon.appendChild(img);
            values.iconFile = iconFile;
        }
    } else if (values.iconFile !== '?') {
        cells.icon.innerHTML = '';
        cells.icon.textContent = '?';
        values.iconFile = '?';
    }

    // Class color -> icon border + bar tint
    var color = classColor(r.classId);
    var barGrad;
    if (color) {
        cells.icon.style.borderColor = color;
        barGrad = 'linear-gradient(90deg, ' + hexToRgba(color, 0.42) + ' 0%, ' + hexToRgba(color, 0.10) + ' 100%)';
    } else {
        cells.icon.style.borderColor = '#3a3d47';
        barGrad = 'linear-gradient(90deg, rgba(140,140,140,0.32) 0%, rgba(140,140,140,0.05) 100%)';
    }
    if (values.barGrad !== barGrad) {
        cells.bar.style.background = barGrad;
        values.barGrad = barGrad;
    }

    // Name
    if (values.name !== r.name) {
        cells.nameText.textContent = cells.nameText.title = r.name;
        values.name = r.name;
    }

    entry.row = r;
    updateRowIcons(entry);

    // Bar width (participants only; hidden on healers via CSS)
    var dmgDisplay = damageFor(r);
    var pct = 0;
    if (!isHealOnly && maxDmg > 0 && dmgDisplay > 0) {
        pct = Math.max(0, (dmgDisplay / maxDmg) * 100);
    }
    if (values.pct !== pct) {
        cells.bar.style.width = pct.toFixed(2) + '%';
        values.pct = pct;
    }

    // Numeric cells
    animateNumber(cells.damage,      values.damage,      dmgDisplay,    fmtNumber);
    animateNumber(cells.received,    values.received,    r.received,    fmtNumber);
    animateNumber(cells.healingDone, values.healingDone, r.healingDone, fmtNumber);
    animateNumber(cells.manaSpent,   values.manaSpent,   r.manaSpent,   fmtNumber);
    animateNumber(cells.manaRegen,   values.manaRegen,   r.manaRegen,   fmtNumber);
    animateNumber(cells.dps,         values.dps,         r.dps,         fmtDps);
    animateNumber(cells.max,         values.max,         r.max,         fmtNumber);
    values.damage      = dmgDisplay;
    values.received    = r.received;
    values.healingDone = r.healingDone;
    values.manaSpent   = r.manaSpent;
    values.manaRegen   = r.manaRegen;
    values.dps         = r.dps;
    values.max         = r.max;
}

// ---------- FLIP reorder ----------
function measurePositions() {
    var map = new Map();
    rowMap.forEach(function (entry, id) {
        map.set(id, entry.tr.getBoundingClientRect().top);
    });
    return map;
}
function animateReorder(oldPos) {
    if (REDUCE_MOTION) return;
    rowMap.forEach(function (entry, id) {
        var oldTop = oldPos.get(id);
        if (oldTop === undefined) return;
        var newTop = entry.tr.getBoundingClientRect().top;
        var delta = oldTop - newTop;
        if (Math.abs(delta) < 1) return;
        var tr = entry.tr;
        tr.style.transition = 'none';
        tr.style.transform = 'translateY(' + delta + 'px)';
        // Force reflow, then let transition run.
        // eslint-disable-next-line no-unused-expressions
        tr.offsetHeight;
        requestAnimationFrame(function () {
            tr.style.transition = 'transform 450ms cubic-bezier(0.2, 0.7, 0.3, 1)';
            tr.style.transform = '';
        });
    });
}

// ---------- Render leaderboard (diff-based) ----------
var _lastLbRows = [];
function renderLeaderboard(rows) {
    _lastLbRows = rows || [];
    var tbody = document.getElementById('lb-body');

    // Partition into participants + healers-only. Filter mob aggregate rows
    // client-side when the user has toggled them off (default).
    var participants = [];
    var healOnly = [];
    for (var i = 0; i < rows.length; i++) {
        var r = rows[i];
        if (!showMobs && isMobRowId(r.id)) continue;
        if (r.participant === false) healOnly.push(r); else participants.push(r);
    }
    // Backend sorts by 'damage' (total). When rank filter ativo, re-sort local
    // por damageFor(rank), assim leaderboard reflete "top X em raid/chefe/etc".
    if (currentRank !== 'all') {
        participants.sort(function (a, b) { return damageFor(b) - damageFor(a); });
    }
    healOnly.sort(function (a, b) { return (b.healingDone || 0) - (a.healingDone || 0); });
    lutaGuild.update(rows.filter(function (r) { return !isMobRowId(r.id); }));
    var ofGuild = function (r) { return lutaGuild.matches(r.guild); };
    participants = participants.filter(ofGuild);
    lastParticipants = participants.slice();   // os botões de copiar levam só a guilda escolhida no filtro
    healOnly = healOnly.filter(ofGuild);

    // Max damage for bar scaling (participants only) — usa valor filtrado
    var maxDmg = 0;
    for (var j = 0; j < participants.length; j++) {
        var v = damageFor(participants[j]);
        if (v > maxDmg) maxDmg = v;
    }


    // FLIP: measure before mutation
    var oldPos = measurePositions();

    // Collect new ids and remove stale
    var nextIds = {};
    for (var a = 0; a < participants.length; a++) nextIds[participants[a].id] = true;
    for (var b = 0; b < healOnly.length; b++) nextIds[healOnly[b].id] = true;
    rowMap.forEach(function (entry, id) {
        if (!nextIds[id]) {
            entry.tr.remove();
            rowMap.delete(id);
        }
    });

    // Divider row (create/remove as needed)
    var needsDivider = healOnly.length > 0;
    if (needsDivider && !dividerRow) {
        dividerRow = document.createElement('tr');
        dividerRow.className = 'section-divider';
        var dtd = document.createElement('td');
        dtd.colSpan = 6 + NUM_COLS.length;   // Nome + 4 de itens e pet + Buffs + números
        dtd.textContent = 'Fora da luta — só cura';
        dividerRow.appendChild(dtd);
    } else if (!needsDivider && dividerRow) {
        dividerRow.remove();
        dividerRow = null;
    }

    // Build desired order and apply
    var desired = [];
    var newlyCreated = [];

    function ensureRow(r, isHealOnly) {
        var entry = rowMap.get(r.id);
        var isNew = false;
        if (!entry) {
            entry = createRow();
            rowMap.set(r.id, entry);
            isNew = true;
        }
        updateRow(entry, r, maxDmg, isHealOnly);
        desired.push(entry.tr);
        if (isNew) newlyCreated.push(entry.tr);
    }

    for (var p = 0; p < participants.length; p++) ensureRow(participants[p], false);
    if (needsDivider) desired.push(dividerRow);
    for (var h = 0; h < healOnly.length; h++) ensureRow(healOnly[h], true);

    // Reorder DOM to match desired sequence with minimal churn.
    // appendChild on an existing child just moves it — safe and cheap.
    for (var d = 0; d < desired.length; d++) tbody.appendChild(desired[d]);

    // FLIP animate reordered rows
    animateReorder(oldPos);

    // Row-enter animation on new rows
    if (!REDUCE_MOTION) {
        for (var n = 0; n < newlyCreated.length; n++) {
            var tr = newlyCreated[n];
            tr.classList.add('row-enter');
            (function (el) {
                setTimeout(function () { el.classList.remove('row-enter'); }, 500);
            })(tr);
        }
    }
}

// ---------- Timer / status / capture ----------
function updateTimer(sec) {
    var s = Math.max(0, Math.floor(sec));
    var m = Math.floor(s / 60);
    var r = s - m * 60;
    document.getElementById('bout-timer').textContent = m + ':' + (r < 10 ? '0' + r : r);
}
function setStatus(text) {
    document.getElementById('status-text').textContent = text;
}
function setAreaCount(msg) {
    // Toolbar pill: jogadores (raw = 0x00xxxxxx bruto, ~= real) + invocações.
    // Mobs normais excluídos por design.
    var players = msg.players || 0;
    var playersRaw = (typeof msg.playersRaw === 'number') ? msg.playersRaw : players;
    var pets = msg.pets || 0;
    var mobs = msg.mobs || 0;
    var other = msg.other || 0;
    var total = msg.total || (players + pets + mobs + other);
    var _ap = document.getElementById('area-players-n');
    if (_ap) _ap.textContent = playersRaw;
    var _ape = document.getElementById('area-pets-n');
    if (_ape) _ape.textContent = pets;

    // Jogadores tab foi removida — setNum já era null-safe
    var setNum = function (id, n) { var el = document.getElementById(id); if (el) el.textContent = n; };
    setNum('area-total', total);
    setNum('area-players', players);
    setNum('area-pets', pets);
    setNum('area-mobs', mobs);
    setNum('area-other', other);
    // Hide the "outros" card when zero — reduces visual noise
    var oc = document.getElementById('card-other');
    if (oc) oc.style.display = other > 0 ? '' : 'none';
}
function setCaptureState(state) {
    console.log('[setCaptureState] ' + state);
    var btnCap  = document.getElementById('btn-capture');
    var btnReset = document.getElementById('btn-reset');
    var indicator = document.getElementById('capture-indicator');
    var label = document.getElementById('capture-label');

    if (btnReset) btnReset.disabled = false;

    if (state === 'running') {
        indicator.classList.add('capturing');
        indicator.classList.remove('stopped');
        label.textContent = 'capturando';
        btnCap.innerHTML = ICON_PAUSE;
        btnCap.classList.remove('stopped');
        btnCap.title = 'Pausar captura — o dano fica guardado. Pets e classes podem ficar incompletos para quem entrar na área durante a pausa.';
        btnCap.dataset.mode = 'stop';
    } else {
        // 'stopped' OR 'idle' — anything not actively capturing shows the play button.
        indicator.classList.remove('capturing');
        indicator.classList.add('stopped');
        label.textContent = 'parado';
        btnCap.innerHTML = ICON_START;
        btnCap.classList.add('stopped');
        btnCap.title = 'Iniciar / continuar captura — soma ao dano atual. Para zerar, use o reset.';
        btnCap.dataset.mode = 'start';
    }
}

// Icon SVGs used by btn-capture toggle. Keep inline (no HTTP round-trip;
// fill=currentColor lets CSS control theming).
var ICON_START = '<svg viewBox="0 0 24 24" aria-hidden="true"><path fill="currentColor" d="M20.494,7.968l-9.54-7A5,5,0,0,0,3,5V19a5,5,0,0,0,7.957,4.031l9.54-7a5,5,0,0,0,0-8.064Zm-1.184,6.45-9.54,7A3,3,0,0,1,5,19V5A2.948,2.948,0,0,1,6.641,2.328,3.018,3.018,0,0,1,8.006,2a2.97,2.97,0,0,1,1.764.589l9.54,7a3,3,0,0,1,0,4.836Z"/></svg>';
var ICON_PAUSE = '<img src="icons/pause.png" alt="pause" aria-hidden="true" />';

// ---------- Clipboard ----------
function fmtDmgShort(n) {
    if (!n || n <= 0) return '0';
    n = Math.round(n);
    if (n < 1000) return String(n);
    if (n < 1000000) return Math.round(n / 1000) + 'k';
    return (n / 1000000).toFixed(1).replace(/\.0$/, '') + 'M';
}
// Formato PT-BR: 1234567 → "1.234.567" (int) ou "1.234.567,89" (decimal).
function fmtNumPt(n, decimals) {
    if (n === null || n === undefined || isNaN(n)) return '0';
    var d = decimals || 0;
    return Number(n).toLocaleString('pt-BR', {
        minimumFractionDigits: d,
        maximumFractionDigits: d
    });
}
// 1234567 → "1,23M" / 12345 → "12,3k" / 123 → "123"  (sempre com vírgula PT-BR).
function fmtDmgCompactPt(n) {
    if (!n || n <= 0) return '0';
    if (n < 1000) return String(Math.round(n));
    if (n < 1000000) return (n / 1000).toFixed(1).replace(/\.0$/, '').replace('.', ',') + 'k';
    return (n / 1000000).toFixed(2).replace(/,?00$/, '').replace(/\.0$/, '').replace('.', ',') + 'M';
}
// Escolhas salvas: id -> true quer dizer escondido.
function loadHidden(key, initial) {
    try { return JSON.parse(localStorage.getItem(key)) || initial || {}; } catch (e) { return initial || {}; }
}

// Partes do texto copiado, na ordem em que saem. Quais entram em cada botão é escolhido nas Configurações.
var COPY_PARTS = [
    { key: 'top',      label: 'Ranking de dano' },
    { key: 'classes',  label: 'Top 5 de dano por classe' },
    { key: 'geral',    label: 'Dano geral (todos os alvos)', only: 'raid' },   // no Geral já é o ranking
    { key: 'cura',     label: 'Cura por classe' },
    { key: 'recebido', label: 'Dano recebido por classe' },
    { key: 'resumo',   label: 'Resumo rápido' }
];
var COPY_MODES = [{ key: 'all', label: 'Geral' }, { key: 'raid', label: 'Raid' }];
function copyPartsOf(mode) { return COPY_PARTS.filter(function (p) { return !p.only || p.only === mode; }); }

// 'all:cura' -> true: a parte fica fora. De início o Geral é só o ranking e o Raid leva tudo.
var hiddenCopy = loadHidden('ws:hiddenCopy', { 'all:classes': true, 'all:cura': true, 'all:recebido': true, 'all:resumo': true });

// mode: 'all' (dano geral) | 'raid' (dano só em boss raid). wanted(parte) diz se ela entra.
// Devolve '' quando não há dano desse tipo ou nenhuma parte foi escolhida.
function buildCopyText(people, mode, wanted) {
    var raid = mode === 'raid';
    function damage(p) { return p.damage || 0; }
    function healing(p) { return p.healingDone || 0; }
    function received(p) { return p.received || 0; }
    var main = raid ? function (p) { return p.damageRaid || 0; } : damage;

    function ranking(value) {
        return people.filter(function (p) { return value(p) > 0; }).sort(function (a, b) { return value(b) - value(a); });
    }
    function numbered(list, value) {
        return list.map(function (p, i) { return (i + 1) + '- ' + p.name + ' ' + fmtDmgShort(value(p)); });
    }
    // Uma lista por classe; a classe com a maior soma vem primeiro.
    function perClass(value, suffix, limit, format) {
        var groups = {}, lines = [];
        ranking(value).forEach(function (p) {
            if (p.classId > 0) (groups[p.classId] = groups[p.classId] || []).push(p);
        });
        function sum(id) { return groups[id].reduce(function (s, p) { return s + value(p); }, 0); }
        Object.keys(groups).sort(function (a, b) { return sum(b) - sum(a); }).forEach(function (id) {
            lines.push('', (CLASS_NAMES[id] || ('Classe ' + id)) + suffix);
            lines = lines.concat(format(groups[id].slice(0, limit)));
        });
        return lines;
    }
    function titled(title, lines) { return lines.length ? [title].concat(lines) : []; }

    var build = {
        top: function () {
            return raid ? ['TOP DANO EM BOSS RAID', '', 'TOP 10 EM BOSS'].concat(numbered(ranking(main).slice(0, 10), main))
                        : titled('TOP DANO GERAL', numbered(ranking(main), main));
        },
        classes: function () {
            return titled('TOP 5 POR CLASSE (' + (raid ? 'dano em boss' : 'dano geral') + ')',
                perClass(main, '', 5, function (list) { return numbered(list, main); }));
        },
        geral: function () { return titled('TOP DANO GERAL', numbered(ranking(damage), damage)); },
        cura: function () {
            return titled('💚 Cura por classe', perClass(healing, ':', Infinity, function (list) {
                return list.map(function (p) {
                    return '· ' + p.name + ' — Cura ' + fmtNumPt(p.healingDone, 0);
                });
            }));
        },
        recebido: function () {
            return titled('🛡️ Dano Recebido por classe', perClass(received, ':', Infinity, function (list) {
                return list.map(function (p) { return '· ' + p.name + ' — ' + fmtNumPt(p.received, 0); });
            }));
        },
        resumo: function () {
            var d = ranking(damage)[0], h = ranking(healing)[0], r = ranking(received)[0], lines = [];
            if (d) lines.push('🥇 Maior dano geral: ' + d.name + ': ' + fmtDmgCompactPt(d.damage));
            if (h) lines.push('💚 Maior cura: ' + h.name);
            if (r) lines.push('🛡️ Maior Masoquista: ' + r.name);
            return titled('Resumo rápido:', lines);
        }
    };
    if (!ranking(main).length) return '';
    var out = [], last = '';
    copyPartsOf(mode).forEach(function (part) {
        var lines = wanted(part.key) ? build[part.key]() : [];
        if (!lines.length) return;
        if (last) out.push.apply(out, last === 'top' && part.key === 'classes' ? [''] : ['', '____', '']);
        out = out.concat(lines);
        last = part.key;
    });
    return out.join('\n');
}

function copyTopToClipboard(mode) {
    var label = mode === 'raid' ? 'Raid' : 'Geral';
    function wanted(part) { return !hiddenCopy[mode + ':' + part]; }
    if (!copyPartsOf(mode).some(function (p) { return wanted(p.key); })) {
        setStatus('Nada marcado para copiar no ' + label + '. Escolha nas Configurações.');
        return;
    }
    var text = buildCopyText(lastParticipants || [], mode, wanted);
    var guild = document.getElementById('luta-guild');
    if (guild.selectedIndex > 0) label += ', só ' + guild.selectedOptions[0].text.replace(/ \(\d+\)$/, '');
    if (!text) { setStatus('Nada para copiar (' + label + ').'); return; }
    var done = function () { setStatus('Texto copiado (' + label + ').'); };
    if (navigator.clipboard && navigator.clipboard.writeText) {
        navigator.clipboard.writeText(text).then(done, function () { fallbackCopy(text); done(); });
    } else {
        fallbackCopy(text);
        done();
    }
}
function fallbackCopy(text) {
    var ta = document.createElement('textarea');
    ta.value = text;
    ta.style.position = 'fixed';
    ta.style.left = '-9999px';
    document.body.appendChild(ta);
    ta.select();
    try { document.execCommand('copy'); } catch (e) {}
    document.body.removeChild(ta);
}

// ---------- Buttons ----------
// Buttons:
//   btn-capture:     single toggle resume/pause (keeps the counters). Default mode = 'start'.
//   btn-reset:       zeroes the counters; the capture keeps its current state.
//   btn-copy-geral:  copia top do dano geral (todos os alvos).
//   btn-copy-raid:   copia top do dano em boss raid (HP > 800k).
document.getElementById('btn-reset').addEventListener('click', function () {
    if (this.disabled) return;
    sendCmd('reset');
});
var _btnCopyGeral = document.getElementById('btn-copy-geral');
if (_btnCopyGeral) _btnCopyGeral.addEventListener('click', function () { copyTopToClipboard('all'); });
var _btnCopyRaid = document.getElementById('btn-copy-raid');
if (_btnCopyRaid) _btnCopyRaid.addEventListener('click', function () { copyTopToClipboard('raid'); });
// Retro-compat: btn-copy antigo (fallback caso HTML velho fique em cache)
var _btnCopyLegacy = document.getElementById('btn-copy');
if (_btnCopyLegacy) _btnCopyLegacy.addEventListener('click', function () { copyTopToClipboard('all'); });
document.getElementById('btn-capture').addEventListener('click', function () {
    var mode = this.dataset.mode || 'start';
    console.log('[btn-capture] click mode=' + mode);
    if (mode === 'start') {
        sendCmd('start-capture');
        setCaptureState('running');
    } else {
        sendCmd('stop-capture');
        setCaptureState('stopped');
    }
});

// Toggle mobs row visibility. Persisted so the choice sticks across runs.
// UI do botão foi removida (área simplificada). Wire só liga se elemento existir.
function applyMobsToggleUi() {
    var btn = document.getElementById('btn-toggle-mobs');
    if (!btn) return;
    if (showMobs) btn.classList.add('active'); else btn.classList.remove('active');
    btn.title = showMobs
        ? 'Ocultar dano de mobs no leaderboard'
        : 'Mostrar dano de mobs no leaderboard';
}
var _btnToggleMobs = document.getElementById('btn-toggle-mobs');
if (_btnToggleMobs) _btnToggleMobs.addEventListener('click', function () {
    showMobs = !showMobs;
    try { localStorage.setItem('ws:showMobs', showMobs ? '1' : '0'); } catch (e) {}
    applyMobsToggleUi();
    // Drop or re-add mob rows on next render — trigger a redraw with the
    // last known participants so we do not wait 1.5s for a fresh push.
    // Cheapest path: remove existing "mobs"/"unresolved" rows now if hiding.
    if (!showMobs) {
        rowMap.forEach(function (entry, id) {
            if (isMobRowId(id)) { entry.tr.remove(); rowMap.delete(id); }
        });
    }
});
applyMobsToggleUi();

document.getElementById('filter-input').addEventListener('input', function (e) {
    var q = e.target.value.toLowerCase();
    var rows = document.querySelectorAll('#lb-body tr');
    for (var i = 0; i < rows.length; i++) {
        var text = rows[i].textContent.toLowerCase();
        rows[i].style.display = text.indexOf(q) >= 0 ? '' : 'none';
    }
});

// ---------- Tabs ----------
var tabButtons = document.querySelectorAll('.tab-btn');
for (var t = 0; t < tabButtons.length; t++) {
    tabButtons[t].addEventListener('click', function (e) {
        var target = e.target.dataset.tab;
        for (var i = 0; i < tabButtons.length; i++) tabButtons[i].classList.remove('active');
        e.target.classList.add('active');
        var panels = document.querySelectorAll('.tab-panel');
        for (var j = 0; j < panels.length; j++) {
            panels[j].classList.toggle('active', panels[j].id === target);
        }
    });
}

// ---------- Players roster ----------
var lastRoster = [];
var playersFilterText = '';
var expandedGuilds = {};

function renderPlayers(roster) {
    lastRoster = Array.isArray(roster) ? roster : [];

    // Group by guild.
    var byGuild = {};
    for (var i = 0; i < lastRoster.length; i++) {
        var p = lastRoster[i];
        var g = (p.guild && p.guild.trim()) ? p.guild.trim() : '';
        if (!byGuild[g]) byGuild[g] = [];
        byGuild[g].push(p);
    }
    var guildNames = Object.keys(byGuild);
    // Named guilds first, sorted by count desc.
    guildNames.sort(function (a, b) {
        if (a === '' && b !== '') return 1;
        if (b === '' && a !== '') return -1;
        return byGuild[b].length - byGuild[a].length;
    });

    // Guilds panel removido — null-safe
    var _gt = document.getElementById('guilds-total');
    if (_gt) _gt.textContent = guildNames.filter(function (g) { return g !== ''; }).length;

    var q = playersFilterText.toLowerCase();
    var list = document.getElementById('guilds-list');
    if (!list) return;   // painel removido, sem renderização
    list.innerHTML = '';
    for (var gi = 0; gi < guildNames.length; gi++) {
        var gname = guildNames[gi];
        // Sort priority (per user request):
        //   1. Known players first (real name + class icon resolved).
        //   2. Then by active-buff count desc.
        //   3. Then alphabetical.
        var members = byGuild[gname].slice().sort(function (a, b) {
            var ak = (a.classId > 0 && !/^0x[0-9a-f]{8}$/i.test(a.name)) ? 1 : 0;
            var bk = (b.classId > 0 && !/^0x[0-9a-f]{8}$/i.test(b.name)) ? 1 : 0;
            if (ak !== bk) return bk - ak;
            var ab = (a.buffs && a.buffs.length) || 0;
            var bb = (b.buffs && b.buffs.length) || 0;
            if (ab !== bb) return bb - ab;
            return a.name.localeCompare(b.name);
        });
        if (q) {
            members = members.filter(function (p) {
                return p.name.toLowerCase().indexOf(q) >= 0 || gname.toLowerCase().indexOf(q) >= 0;
            });
            if (members.length === 0) continue;
        }

        // Expand by default; user can collapse individually.
        var isOpen = expandedGuilds[gname] !== false;
        if (q && members.length > 0) isOpen = true;

        var block = document.createElement('div');
        block.className = 'guild-block' + (isOpen ? ' open' : '');

        var hdr = document.createElement('div');
        hdr.className = 'guild-header';
        hdr.appendChild(elem('span', 'chevron'));
        var gnEl = elem('span', 'guild-name' + (gname === '' ? ' none' : ''));
        gnEl.textContent = gname === '' ? 'Sem guilda / desconhecida' : gname;
        hdr.appendChild(gnEl);
        var gc = elem('span', 'guild-count');
        gc.textContent = members.length;
        hdr.appendChild(gc);
        (function (name) {
            hdr.addEventListener('click', function () {
                // Default state is OPEN; toggle inverts.
                var currentlyOpen = expandedGuilds[name] !== false;
                expandedGuilds[name] = !currentlyOpen;
                renderPlayers(lastRoster);
            });
        })(gname);
        block.appendChild(hdr);

        var mDiv = document.createElement('div');
        mDiv.className = 'guild-members';
        for (var mi = 0; mi < members.length; mi++) {
            mDiv.appendChild(buildPlayerRow(members[mi]));
        }
        block.appendChild(mDiv);
        list.appendChild(block);
    }
}

function buildPlayerRow(p) {
    var row = document.createElement('div');
    row.className = 'player-row';

    var icon = document.createElement('span');
    icon.className = 'class-icon';
    if (p.classId && p.classIconFile) {
        var img = document.createElement('img');
        img.src = '../class-icons/individual/' + p.classIconFile;
        icon.appendChild(img);
        var c = classColor(p.classId);
        if (c) icon.style.borderColor = c;
    } else {
        icon.textContent = '?';
    }
    row.appendChild(icon);

    var name = elem('span', 'p-name');
    name.textContent = p.name;
    row.appendChild(name);

    // Buffs — decoded from tag=429 (consumable apply) [MEDIDO].
    var buffs = elem('span', 'p-buffs');
    if (Array.isArray(p.buffs)) {
        for (var bi = 0; bi < p.buffs.length; bi++) {
            var b = p.buffs[bi];
            var img = document.createElement('img');
            img.className = 'buff-icon buff-' + (b.cat || 'outro');
            img.src = buffIconPath(b.cat);
            img.alt = b.cat || '';
            img.dataset.name = b.name;
            img.dataset.remain = b.remainSec < 0 ? 'permanente' : formatDurationShort(b.remainSec);
            // Custom instant-tooltip (native title has ~500ms delay).
            attachInstantTooltip(img);
            buffs.appendChild(img);
        }
    }
    row.appendChild(buffs);

    return row;
}
// Imagem do próprio item; sem ela, a da categoria.
function itemIconPath(b) { return b.icon ? gameIconPath(b.icon) : buffIconPath(b.cat); }
function gameIconPath(n) { return '../game-icons/' + n + '.png'; }

function buffIconPath(cat) {
    switch (cat) {
        case 'poção':      return '../buff-icons/pocao.png';
        case 'pergaminho': return '../buff-icons/pergaminho.png';
        case 'comida':     return '../buff-icons/comida.png';
        case 'pot cura':   return '../buff-icons/potcura.png';
        default:           return '../buff-icons/pocao.png';
    }
}
// Single reusable tooltip node — no delay, follows cursor lightly.
var _tt = null;
function tooltipNode() {
    if (_tt) return _tt;
    _tt = document.createElement('div');
    _tt.className = 'instant-tooltip';
    _tt.style.display = 'none';
    document.body.appendChild(_tt);
    return _tt;
}
function attachInstantTooltip(el) {
    el.addEventListener('mouseenter', function (e) {
        var t = tooltipNode();
        t.textContent = (el.dataset.name || '') + ' — ' + (el.dataset.remain || '');
        t.style.display = 'block';
        positionTooltip(t, e);
    });
    el.addEventListener('mousemove', function (e) { if (_tt) positionTooltip(_tt, e); });
    el.addEventListener('mouseleave', function () { if (_tt) _tt.style.display = 'none'; });
}
function positionTooltip(t, e) {
    var pad = 12;
    var x = e.clientX + pad;
    var y = e.clientY + pad;
    // Keep on-screen
    var r = t.getBoundingClientRect();
    var vw = window.innerWidth, vh = window.innerHeight;
    if (x + r.width > vw - 4) x = e.clientX - r.width - pad;
    if (y + r.height > vh - 4) y = e.clientY - r.height - pad;
    t.style.left = x + 'px';
    t.style.top  = y + 'px';
}
function formatDurationShort(sec) {
    if (sec < 60) return Math.round(sec) + 's';
    if (sec < 3600) return Math.round(sec / 60) + 'min';
    return (sec / 3600).toFixed(1) + 'h';
}

function elem(tag, cls) { var e = document.createElement(tag); if (cls) e.className = cls; return e; }

var pf = document.getElementById('players-filter');
if (pf) {
    pf.addEventListener('input', function (e) {
        playersFilterText = e.target.value || '';
        renderPlayers(lastRoster);
    });
}

// ---------- Na área (lida do jogo) ----------
var NEARBY_SLOTS = ['poção', 'pergaminho', 'comida'];   // "pergaminho" = card/carta/tábua
var PAW = '<svg viewBox="0 0 24 24" aria-hidden="true"><path fill="currentColor" d="M12 11c-3 0-6 3.2-6 6.2C6 19.300 7.400 20 9 20c1.200 0 2-.500 3-.500s1.800.500 3 .500c1.600 0 3-.700 3-2.800C18 14.200 15 11 12 11zM5 8.500c-1.200 0-2 1.200-2 2.600s.800 2.500 2 2.500 2-1.100 2-2.500-.800-2.600-2-2.600zm14 0c-1.200 0-2 1.200-2 2.600s.800 2.500 2 2.500 2-1.100 2-2.500-.800-2.600-2-2.600zM9 4C7.800 4 7 5.300 7 6.800S7.800 9.500 9 9.500s2-1.200 2-2.700S10.200 4 9 4zm6 0c-1.200 0-2 1.300-2 2.800s.800 2.700 2 2.700 2-1.200 2-2.700S16.200 4 15 4z"/></svg>';
var nearbyRows = new Map();   // id -> { tr, key, icons }

function buffSlot(cat) { return NEARBY_SLOTS.indexOf(cat) < 0 ? 'poção' : cat; }
function remainText(sec) { return sec < 0 ? 'sem prazo' : formatDurationShort(sec); }

// Quais buffs mostrar, separado para você e para os outros, como nas opções do jogo.
// "types" são os números que o jogo dá a cada grupo (GameData.EffectType).
var BUFF_GROUPS = [
    { key: 'temporada',  types: [3],    label: 'Temporada de Atividades' },
    { key: 'arena',      types: [1, 2], label: 'Arena' },
    { key: 'eventos',    types: [4, 6, 7], label: 'Evento global' },
    { key: 'castelo',    types: [5],    label: 'Castelo e guilda' },
    { key: 'bonus',      types: [100],  label: 'Outros bônus' },   // longos e sem nome nas tabelas do jogo
    { key: 'habilidade', types: [0],    label: 'Habilidades e talentos' }
];
var hiddenBuffs = loadHidden('ws:hiddenBuffs');       // 'eu:arena' -> true
var hiddenColumns = loadHidden('ws:hiddenColumns');   // 'col-dps' -> true
var lastNearby = null, nearbyById = {};

function buffVisible(who, type) {
    // Tipo que uma atualização do jogo criar continua aparecendo até entrar na lista.
    return !BUFF_GROUPS.some(function (g) { return g.types.indexOf(type) >= 0 && hiddenBuffs[who + ':' + g.key]; });
}

// Colunas de números da aba Dano que podem ser escondidas. Só some da tela: a conta continua.
var HIDEABLE_COLUMNS = [
    { cls: 'col-received',   label: 'Recebido' },
    { cls: 'col-heal-done',  label: 'Cura total' },
    { cls: 'col-mana-spent', label: 'Mana gasta' },
    { cls: 'col-mana-regen', label: 'Mana regenerada' },
    { cls: 'col-dps',        label: 'DPS' },
    { cls: 'col-max',        label: 'Hit máximo' }
];

// Tela de configurações: marcado aparece, desmarcado some. Vale na hora e fica salvo.
// Para uma seção nova, some um settingsSection() ao HTML abaixo.
(function wireSettings() {
    var overlay = document.getElementById('settings-overlay'), body = document.getElementById('settings-body');
    var opener = document.getElementById('btn-settings'), closer = document.getElementById('settings-close');
    var sheet = document.head.appendChild(document.createElement('style'));
    var stores = { buffs: hiddenBuffs, columns: hiddenColumns, copy: hiddenCopy };

    function box(store, id, label) {
        return '<input type="checkbox" data-store="' + store + '" data-id="' + id + '" aria-label="' + label + '">';
    }
    function settingsSection(title, hint, content) {
        return '<section class="settings-section"><h3>' + title + '</h3><p>' + hint + '</p>' + content + '</section>';
    }
    body.innerHTML = settingsSection('Buffs nos personagens', 'Quais buffs aparecem nas abas Dano e Na área.',
        '<table><thead><tr><td></td><th scope="col">Em você</th><th scope="col">Nos outros</th></tr></thead><tbody>'
        + BUFF_GROUPS.map(function (g) {
            return '<tr><th scope="row">' + g.label + '</th><td>' + box('buffs', 'eu:' + g.key, g.label + ' em você')
                + '</td><td>' + box('buffs', 'outros:' + g.key, g.label + ' nos outros') + '</td></tr>';
        }).join('') + '</tbody></table>')
        + settingsSection('Dados de dano', 'Quais colunas aparecem na aba Dano. A conta continua mesmo com a coluna escondida.',
        '<div class="settings-list">' + HIDEABLE_COLUMNS.map(function (c) {
            return '<label>' + c.label + box('columns', c.cls, c.label) + '</label>';
        }).join('') + '</div>')
        + settingsSection('Texto copiado', 'O que entra no texto de cada botão de copiar.',
        '<table><thead><tr><td></td>' + COPY_MODES.map(function (m) { return '<th scope="col">' + m.label + '</th>'; }).join('')
        + '</tr></thead><tbody><tr><th scope="row">Modelo</th>' + COPY_MODES.map(function (m) {
            return '<td><select data-mode="' + m.key + '" aria-label="Modelo do texto ' + m.label + '"><option value="simples">Simples</option>'
                + '<option value="completo">Completo</option><option value="" hidden>Do seu jeito</option></select></td>';
        }).join('') + '</tr>' + COPY_PARTS.map(function (p) {
            return '<tr><th scope="row">' + p.label + '</th>' + COPY_MODES.map(function (m) {
                return '<td>' + (p.only && p.only !== m.key ? '–' : box('copy', m.key + ':' + p.key, p.label + ' no ' + m.label)) + '</td>';
            }).join('') + '</tr>';
        }).join('') + '</tbody></table>');

    // Modelo: simples leva só o ranking, completo leva tudo.
    function inModel(model, part) { return model === 'completo' || part.key === 'top'; }
    function currentModel(mode) {
        return ['simples', 'completo'].filter(function (model) {
            return copyPartsOf(mode).every(function (p) { return inModel(model, p) === !hiddenCopy[mode + ':' + p.key]; });
        })[0] || '';
    }

    function apply() {
        sheet.textContent = HIDEABLE_COLUMNS.filter(function (c) { return hiddenColumns[c.cls]; })
            .map(function (c) { return '#tab-luta .' + c.cls + ' { display: none; }'; }).join('\n');
        body.querySelectorAll('input').forEach(function (b) { b.checked = !stores[b.dataset.store][b.dataset.id]; });
        body.querySelectorAll('select').forEach(function (s) { s.value = currentModel(s.dataset.mode); });
    }
    function changed() {
        try {
            localStorage.setItem('ws:hiddenBuffs', JSON.stringify(hiddenBuffs));
            localStorage.setItem('ws:hiddenColumns', JSON.stringify(hiddenColumns));
            localStorage.setItem('ws:hiddenCopy', JSON.stringify(hiddenCopy));
        } catch (err) {}
        apply();
        if (lastNearby) renderNearby(lastNearby, '');
    }
    function show(open) {
        if (open === !overlay.classList.contains('hidden')) return;
        overlay.classList.toggle('hidden', !open);
        (open ? closer : opener).focus();
    }
    opener.addEventListener('click', function () { show(true); });
    closer.addEventListener('click', function () { show(false); });
    overlay.addEventListener('click', function (e) { if (e.target === overlay) show(false); });
    document.addEventListener('keydown', function (e) { if (e.key === 'Escape') show(false); });
    document.getElementById('settings-show-all').addEventListener('click', function () {
        [hiddenBuffs, hiddenColumns].forEach(function (s) { Object.keys(s).forEach(function (id) { delete s[id]; }); });   // o texto copiado não muda
        changed();
    });
    body.addEventListener('change', function (e) {
        function set(store, id, on) { if (on) delete store[id]; else store[id] = true; }
        var d = e.target.dataset;
        if (d.mode) copyPartsOf(d.mode).forEach(function (p) { set(hiddenCopy, d.mode + ':' + p.key, inModel(e.target.value, p)); });
        else set(stores[d.store], d.id, e.target.checked);
        changed();
    });
    apply();
})();

function renderNearby(people, error) {
    people = Array.isArray(people) ? people : [];
    var ok = !error;
    document.getElementById('nearby-count').textContent = ok ? people.length : '';
    document.getElementById('nearby-table').classList.toggle('hidden', !ok);
    var empty = document.getElementById('nearby-empty');
    empty.classList.toggle('hidden', ok);
    if (!ok) empty.textContent = 'Lista indisponível: ' + error + '.';

    lastNearby = ok ? people : null;
    nearbyById = {};
    if (ok) people.forEach(function (p) { nearbyById[p.id] = p; });
    rowMap.forEach(function (entry) { if (entry.row) updateRowIcons(entry); });
    people.sort(function (a, b) { return a.name.localeCompare(b.name); });
    var body = document.getElementById('nearby-body');
    var seen = {};
    for (var i = 0; i < people.length; i++) {
        var p = people[i];
        seen[p.id] = true;
        var effects = visibleEffects(p);
        // Refaz a linha só quando algo além de vida e tempo mudou: recriar a cada
        // leitura faria a dica sumir enquanto o mouse está em cima.
        var key = JSON.stringify([p.name, p.guild, p.level, p.classId, p.me]) + iconKey(p, effects);
        var row = nearbyRows.get(p.id);
        if (!row || row.key !== key) {
            var fresh = buildNearbyRow(p, effects);
            fresh.key = key;
            if (row) row.tr.remove();
            row = fresh;
            nearbyRows.set(p.id, row);
        }
        setDead(row.tr, row.name, p);
        setParty(row.name, p.party);
        row.dead = p.deadSec >= 0;
        row.party = p.party;
        row.hp.textContent = p.hpMax ? p.hp.toLocaleString('pt-BR') + ' / ' + p.hpMax.toLocaleString('pt-BR') : '–';
        setRemain(row, p, effects);
        if (body.children[i] !== row.tr) body.insertBefore(row.tr, body.children[i] || null);
    }
    nearbyRows.forEach(function (row, id) {
        if (!seen[id]) { row.tr.remove(); nearbyRows.delete(id); }
    });
    nearbyGuild.update(people);
    var dead = people.filter(function (p) { return p.deadSec >= 0; }).length;
    document.getElementById('btn-only-dead').textContent = 'Só mortos (' + dead + ')';
    var party = people.filter(function (p) { return p.party; }).length;
    document.getElementById('btn-only-party').textContent = 'Só minha PT (' + party + ')';
    filterNearby();
}

function buildNearbyRow(p, effects) {
    var tr = document.createElement('tr');
    var row = { tr: tr, icons: [], effects: [], hp: null };
    var text = function (cls, value) {
        var td = elem('td', cls);
        td.textContent = value;
        tr.appendChild(td);
        return td;
    };

    var nameTd = text('', '');
    var wrap = elem('span', 'nearby-name');
    var icon = elem('span', 'class-icon');
    if (p.classIconFile) {
        var ci = document.createElement('img');
        ci.src = '../class-icons/individual/' + p.classIconFile;
        icon.appendChild(ci);
        icon.title = CLASS_NAMES[p.classId] || '';
        var c = classColor(p.classId);
        if (c) icon.style.borderColor = c;
    }
    wrap.appendChild(icon);
    var nm = elem('span', '');
    nm.textContent = p.name;
    wrap.appendChild(nm);
    if (p.me) {
        var tag = elem('span', 'nearby-me');
        tag.textContent = 'você';
        wrap.appendChild(tag);
    }
    nameTd.appendChild(wrap);
    row.name = wrap;

    text('col-num', p.level || '–');
    text('nearby-guild', p.guild || '—');
    row.hp = text('col-num', '');

    var made = iconCells(p, effects);
    made.cells.forEach(function (td) { tr.appendChild(td); });
    row.icons = made.icons;
    row.effects = made.effects;
    row.guild = p.guild;
    tr.dataset.search = [p.name, p.guild, CLASS_NAMES[p.classId] || '']
        .concat(p.buffs.map(function (b) { return b.name; }), p.pets.map(function (a) { return a.name; }),
            effects.map(function (e) { return e.name; })).join(' ').toLowerCase();
    return row;
}

// Células de poção, card, comida, pet e buffs, iguais nas abas Dano e Na área.
function iconCells(p, effects) {
    var out = { cells: [], icons: [], effects: [] }, slots = {};
    var cell = function (cls) { var td = elem('td', cls); out.cells.push(td); return td; };
    NEARBY_SLOTS.forEach(function (cat) { slots[cat] = cell('nearby-slot'); });
    p.buffs.forEach(function (b) {
        var im = elem('img', 'nearby-icon buff-' + (b.castle ? 'castelo' : b.cat));
        im.src = itemIconPath(b);
        im.alt = b.name;
        im.dataset.name = b.name;
        attachInstantTooltip(im);
        slots[buffSlot(b.cat)].appendChild(im);
        out.icons.push(im);
    });
    var pet = cell('nearby-slot'), petCount = {};
    p.pets.forEach(function (a) { petCount[a.name] = (petCount[a.name] || 0) + 1; });
    p.pets.forEach(function (a) {
        if (!petCount[a.name]) return;   // repetido: já entrou com a quantidade
        var box = countedIcon(a.icon, a.name, petCount[a.name], 'nearby-pet');
        box.dataset.remain = petCount[a.name] > 1 ? petCount[a.name] + ' pets' : 'pet';
        pet.appendChild(box);
        petCount[a.name] = 0;
    });
    // Lugar vazio continua marcado, para os ícones ficarem sempre na mesma coluna.
    out.cells.forEach(function (td) {
        if (!td.firstChild) td.appendChild(elem('span', 'nearby-icon nearby-none'));
    });
    var fx = cell('nearby-effects');
    effects.forEach(function (e) {
        var box = countedIcon(e.icon, e.name, e.stacks, '');
        fx.appendChild(box);
        out.effects.push(box);
    });
    return out;
}

function visibleEffects(p) {
    return p.effects.filter(function (e) { return buffVisible(p.me ? 'eu' : 'outros', e.type); });
}

// Muda quando algum ícone muda; o tempo restante fica de fora para não refazer tudo a cada leitura.
function iconKey(p, effects) {
    return JSON.stringify([p.pets, p.buffs.map(function (b) { return b.cat + b.icon + b.name; }),
        effects.map(function (e) { return e.icon + e.name + e.stacks; })]);
}

function setRemain(made, p, effects) {
    made.icons.forEach(function (im, k) { im.dataset.remain = remainText(p.buffs[k].remainSec); });
    made.effects.forEach(function (box, k) { box.dataset.remain = remainText(effects[k].remainSec); });
}

// Etiqueta "PT" de quem está no seu grupo. O jogo só informa o seu, não o dos outros.
function setParty(nameBox, inParty) {
    var tag = nameBox.querySelector('.party-tag');
    if (!inParty) { if (tag) tag.remove(); return; }
    if (tag) return;
    tag = elem('span', 'party-tag');
    tag.textContent = 'PT';
    tag.title = 'No seu grupo';
    nameBox.insertBefore(tag, nameBox.querySelector('.dead-tag'));
}

// Etiqueta "morto 0:23" ao lado do nome. O relógio anda sozinho entre uma leitura e outra.
function setDead(tr, nameBox, p) {
    var dead = !!p && p.deadSec >= 0, tag = nameBox.querySelector('.dead-tag');
    tr.classList.toggle('is-dead', dead);
    if (!dead) { if (tag) tag.remove(); return; }
    if (!tag) {
        tag = elem('span', 'dead-tag');
        nameBox.appendChild(tag);
    }
    // Guarda o instante da morte; só corrige se a diferença for real, senão o contador treme.
    var since = Date.now() - p.deadSec * 1000;
    if (!tag._since || Math.abs(tag._since - since) > 700) tag._since = since;
    tag._atLeast = p.deadAtLeast;
    tag.title = p.deadAtLeast ? 'Já estava no chão quando apareceu: o tempo real é maior' : 'Tempo no chão';
    tickDead(tag);
}
function tickDead(tag) {
    var s = Math.max(0, Math.floor((Date.now() - tag._since) / 1000));
    tag.textContent = 'morto ' + (tag._atLeast ? '+' : '') + Math.floor(s / 60) + ':' + ('0' + s % 60).slice(-2);
}
setInterval(function () { document.querySelectorAll('.dead-tag').forEach(tickDead); }, 1000);

// Aba Dano: quem está perto usa a lista da área; longe, só os itens vistos na captura.
function updateRowIcons(entry) {
    var r = entry.row, p = nearbyById[r.id] || { me: false, buffs: r.buffs || [], pets: [], effects: [] };
    var effects = visibleEffects(p), key = iconKey(p, effects);
    if (entry.iconKey !== key) {
        var made = iconCells(p, effects);
        made.cells.forEach(function (td, k) { entry.tr.replaceChild(td, entry.tr.children[k + 1]); });
        entry.made = made;
        entry.iconKey = key;
    }
    setRemain(entry.made, p, effects);
    setDead(entry.tr, entry.cells.nameText.parentNode, nearbyById[r.id]);
    setParty(entry.cells.nameText.parentNode, r.party);
}

// Ícone do jogo com a quantidade no canto. Sem imagem, vira a patinha (só acontece com pet).
function countedIcon(icon, name, count, cls) {
    var box = elem('span', 'nearby-icon ' + cls);
    if (icon) {
        var im = document.createElement('img');
        im.src = gameIconPath(icon);
        im.alt = name;
        box.appendChild(im);
    } else if (cls === 'nearby-pet') box.innerHTML = PAW;
    else {
        box.classList.add('nearby-unknown');   // bônus sem imagem no jogo
        box.appendChild(elem('span', '')).textContent = '?';
    }
    if (count > 1) {
        var n = elem('span', 'nearby-count-badge');
        n.textContent = count;
        box.appendChild(n);
    }
    box.dataset.name = name;
    attachInstantTooltip(box);
    return box;
}

function filterNearby() {
    var q = document.getElementById('nearby-filter').value.trim().toLowerCase();
    nearbyRows.forEach(function (row) {
        row.tr.style.display = row.tr.dataset.search.indexOf(q) >= 0 && nearbyGuild.matches(row.guild) && (!onlyDead || row.dead) && (!onlyParty || row.party) ? '' : 'none';
    });
}
document.getElementById('nearby-filter').addEventListener('input', filterNearby);
var onlyDead = false, onlyParty = false;
function filterButton(id, flip) {
    document.getElementById(id).addEventListener('click', function () {
        var on = flip();
        this.classList.toggle('active', on);
        this.setAttribute('aria-pressed', on);
        filterNearby();
    });
}
filterButton('btn-only-dead', function () { return onlyDead = !onlyDead; });
filterButton('btn-only-party', function () { return onlyParty = !onlyParty; });
var nearbyGuild = guildFilter('nearby-guild-filter', filterNearby);

// ---------- Local clock ----------
function tickClock() {
    var d = new Date();
    var hh = d.getHours(); var mm = d.getMinutes();
    document.getElementById('clock').textContent =
        (hh < 10 ? '0' + hh : hh) + ':' + (mm < 10 ? '0' + mm : mm);
}
tickClock();
setInterval(tickClock, 30000);

// Rank tabs — filtra dano exibido no leaderboard por rank do target
(function wireRankTabs() {
    var tabs = document.querySelectorAll('.rank-tab');
    for (var i = 0; i < tabs.length; i++) {
        tabs[i].addEventListener('click', function (ev) {
            var rank = ev.currentTarget.getAttribute('data-rank') || 'all';
            if (rank === currentRank) return;
            currentRank = rank;
            for (var k = 0; k < tabs.length; k++) tabs[k].classList.remove('active');
            ev.currentTarget.classList.add('active');
            // Re-render com rows atuais
            if (_lastLbRows && _lastLbRows.length) renderLeaderboard(_lastLbRows);
        });
    }
})();

// ===== Tab switching =====
var currentTab = 'luta';
function switchTab(tabName) {
    currentTab = tabName;
    document.querySelectorAll('.tab-btn').forEach(function (btn) {
        var active = btn.getAttribute('data-tab') === tabName;
        btn.classList.toggle('active', active);
        btn.setAttribute('aria-selected', active ? 'true' : 'false');
    });
    document.querySelectorAll('.tab-panel').forEach(function (panel) {
        panel.classList.toggle('active', panel.id === 'tab-' + tabName);
    });
    if (tabName === 'chat') scrollChatToBottom(true);
}

// ===== Chat state =====
var chatMessages = [];          // array of msg objects
var hiddenChannelNames = {};    // channelName -> true means hidden
var chatAutoScroll = true;      // false when user has scrolled up
var MAX_CHAT_DOM = 500;

// ===== Reply compose state =====
var _replyLang = 'en';
var _charLimit = 100;
var _typeToGameTimer = null;
var _composeTrTimeout = null;
var _composeRequestId = 0;

// Channel name -> badge css class
var CHANNEL_CSS = { 'guild': 'guild', 'mercado': 'mercado', 'area': 'area', 'global': 'global', 'world': 'world', 'group': 'group', 'pm': 'pm' };

function channelCss(channelName) {
    if (channelName && channelName.indexOf('outro') === 0) return 'outro';
    return CHANNEL_CSS[channelName] || '';
}

function buildChatLine(msg) {
    var div = document.createElement('div');
    div.className = 'chat-line' + (msg.lang !== 'pt' && msg.lang !== '?' ? ' lang-' + msg.lang : '');
    div.id = 'cm-' + msg.id;
    div.dataset.channel = String(msg.channel);
    div.dataset.channelName = msg.channelName || '?';
    div.dataset.lang = msg.lang || '?';
    // Apply channel visibility
    applyChatFilter(div);

    var timeEl = document.createElement('span');
    timeEl.className = 'chat-time';
    timeEl.textContent = msg.ts || '';
    div.appendChild(timeEl);

    if (msg.channelName && msg.channelName !== '?') {
        var chBadge = document.createElement('span');
        chBadge.className = 'chat-channel-badge ' + channelCss(msg.channelName);
        chBadge.textContent = msg.channelName;
        div.appendChild(chBadge);
    }

    var sender = document.createElement('span');
    sender.className = 'chat-sender';
    sender.textContent = msg.sender || '';
    div.appendChild(sender);

    var sep = document.createElement('span');
    sep.className = 'chat-sep';
    sep.textContent = ':';
    div.appendChild(sep);

    if (msg.lang && msg.lang !== 'pt' && msg.lang !== '?') {
        var langBadge = document.createElement('span');
        langBadge.className = 'chat-lang-badge ' + msg.lang;
        langBadge.textContent = msg.lang.toUpperCase();
        div.appendChild(langBadge);
    }

    var textEl = document.createElement('span');
    textEl.className = 'chat-text';
    textEl.dataset.original = msg.text || '';
    textEl.dataset.translation = '';
    textEl.textContent = msg.text || '';
    div.appendChild(textEl);

    if (msg.lang && msg.lang !== 'pt' && msg.lang !== '?') {
        var reBtn = document.createElement('button');
        reBtn.className = 'chat-retranslate-btn';
        reBtn.title = 'Retraduzir (ignora cache)';
        reBtn.textContent = '↺';
        reBtn.setAttribute('data-msg-id', msg.id);
        reBtn.addEventListener('click', function () {
            sendCmd('retranslate_msg', { id: parseInt(this.getAttribute('data-msg-id'), 10) });
        });
        div.appendChild(reBtn);
    }

    if (msg.status === 'pending') {
        div.classList.add('pending');
        textEl.title = 'Traduzindo...';
    } else if (msg.status === 'manual_pending' && msg.lang !== 'pt') {
        div.classList.add('manual_pending');
        var trBtn = document.createElement('button');
        trBtn.className = 'chat-translate-btn';
        trBtn.title = 'Traduzir';
        trBtn.textContent = '🌐';
        (function (capturedId, capturedBtn, capturedDiv) {
            capturedBtn.addEventListener('click', function (e) {
                e.stopPropagation();
                capturedDiv.classList.remove('manual_pending');
                capturedDiv.classList.add('pending');
                capturedBtn.remove();
                sendCmd('translate_msg', { id: capturedId });
            });
        })(msg.id, trBtn, div);
        div.appendChild(trBtn);
    }

    var provEl = document.createElement('span');
    provEl.className = 'chat-provider-badge';
    div.appendChild(provEl);

    // Click to toggle original/translation
    div.addEventListener('click', function () {
        var el = div.querySelector('.chat-text');
        if (!el || !el.dataset.translation) return;
        var showing = el.dataset.showing === 'original';
        el.textContent = showing ? (el.dataset.translation || el.dataset.original) : el.dataset.original;
        el.dataset.showing = showing ? '' : 'original';
    });

    return div;
}

function applyChatFilter(div) {
    var chName = div.dataset.channelName || '';
    div.style.display = hiddenChannelNames[chName] ? 'none' : '';
}

function updateChatLineTr(id, translation, provider, status) {
    var div = document.getElementById('cm-' + id);
    if (!div) return;
    var textEl = div.querySelector('.chat-text');
    if (!textEl) return;
    var provEl = div.querySelector('.chat-provider-badge');

    // Update status classes
    div.classList.remove('pending', 'translated', 'error', 'manual_pending');
    var trBtn = div.querySelector('.chat-translate-btn');
    if (trBtn) trBtn.remove();
    if (status === 'translated') {
        div.classList.add('translated');
        textEl.dataset.translation = translation || '';
        textEl.title = 'Original: ' + (textEl.dataset.original || '');
        textEl.textContent = translation || textEl.dataset.original;
        if (provEl) provEl.textContent = 'via ' + (provider || '');
    } else if (status === 'error') {
        div.classList.add('error');
        textEl.title = 'Falha na tradução';
        if (provEl) provEl.textContent = '⚠';
    }
}

function appendChatMessage(msg) {
    chatMessages.push(msg);
    var list = document.getElementById('chat-list');
    if (!list) return;
    // Prune oldest if over MAX_CHAT_DOM
    while (list.children.length >= MAX_CHAT_DOM) {
        list.removeChild(list.firstChild);
        chatMessages.shift();
    }
    var div = buildChatLine(msg);
    list.appendChild(div);
    if (chatAutoScroll) scrollChatToBottom(false);
}

function scrollChatToBottom(force) {
    var list = document.getElementById('chat-list');
    if (!list) return;
    if (force || chatAutoScroll) {
        list.scrollTop = list.scrollHeight;
        hideChatScrollBtn();
    }
}

function hideChatScrollBtn() {
    var btn = document.getElementById('btn-scroll-down');
    if (btn) btn.classList.add('hidden');
}
function showChatScrollBtn() {
    var btn = document.getElementById('btn-scroll-down');
    if (btn) btn.classList.remove('hidden');
}

// IPC handlers for chat
function handleChatMsgs(msgs) {
    if (!Array.isArray(msgs)) return;
    for (var i = 0; i < msgs.length; i++) appendChatMessage(msgs[i]);
}

function handleChatTranslation(msg) {
    // Find in chatMessages array and update
    for (var i = chatMessages.length - 1; i >= 0; i--) {
        if (chatMessages[i].id === msg.id) {
            chatMessages[i].status = msg.status;
            chatMessages[i].translation = msg.translation;
            chatMessages[i].provider = msg.provider;
            break;
        }
    }
    updateChatLineTr(msg.id, msg.translation, msg.provider, msg.status);
}

// Wire up chat IPC — extend the existing message dispatcher
// (we patch it by adding cases here using a wrapper)
(function () {
    if (!window.chrome || !window.chrome.webview) return;
    // The original listener is already registered. We add a second listener
    // for the new message types — WebView2 fires all listeners.
    window.chrome.webview.addEventListener('message', function (e) {
        var msg = e.data;
        if (!msg || !msg.type) return;
        if (msg.type === 'chat_msgs') handleChatMsgs(msg.msgs);
        else if (msg.type === 'chat_tr') handleChatTranslation(msg);
        else if (msg.type === 'clear_chat') {
            var list = document.getElementById('chat-list');
            if (list) list.innerHTML = '';
            chatAutoScroll = true;
        }
        else if (msg.type === 'compose_tr') handleComposeTr(msg);
        else if (msg.type === 'reply_config') {
            if (msg.lang) { _replyLang = msg.lang; activateLangBtn(_replyLang); }
            if (msg.charLimit) { _charLimit = msg.charLimit; updateCharCount(); }
        }
    });
})();

// Wire up chat UI on DOMContentLoaded
document.addEventListener('DOMContentLoaded', function () {
    // Tab buttons
    document.querySelectorAll('.tab-btn').forEach(function (btn) {
        btn.addEventListener('click', function () {
            switchTab(btn.getAttribute('data-tab'));
        });
    });

    // Channel visibility toggles
    var filterGroup = document.querySelector('.ch-filter-group');
    if (filterGroup) {
        filterGroup.addEventListener('click', function (ev) {
            // "Mostrar todos" resets all hidden channels
            var allBtn = ev.target.closest('.ch-vis-all-btn');
            if (allBtn) {
                hiddenChannelNames = {};
                filterGroup.querySelectorAll('.ch-vis-btn.hiding').forEach(function (b) {
                    b.classList.remove('hiding');
                });
                var list = document.getElementById('chat-list');
                if (list) list.querySelectorAll('.chat-line').forEach(function (div) {
                    div.style.display = '';
                });
                return;
            }
            // Individual channel toggle — click = hide, click again = show
            var btn = ev.target.closest('.ch-vis-btn');
            if (!btn) return;
            var chName = btn.getAttribute('data-ch-name');
            if (!chName) return;
            var nowHiding = !btn.classList.contains('hiding');
            btn.classList.toggle('hiding', nowHiding);
            if (nowHiding) {
                hiddenChannelNames[chName] = true;
            } else {
                delete hiddenChannelNames[chName];
            }
            var list = document.getElementById('chat-list');
            if (!list) return;
            list.querySelectorAll('.chat-line').forEach(function (div) {
                applyChatFilter(div);
            });
        });
    }

    // Auto-scroll detection
    var chatList = document.getElementById('chat-list');
    if (chatList) {
        chatList.addEventListener('scroll', function () {
            var atBottom = chatList.scrollHeight - chatList.scrollTop - chatList.clientHeight < 60;
            chatAutoScroll = atBottom;
            if (atBottom) hideChatScrollBtn(); else showChatScrollBtn();
        });
    }

    // Scroll-down button
    var btnDown = document.getElementById('btn-scroll-down');
    if (btnDown) {
        btnDown.addEventListener('click', function () {
            chatAutoScroll = true;
            scrollChatToBottom(true);
        });
    }

    // Clear chat button — 2-stage confirm (3s timeout)
    var btnClearChat = document.getElementById('btn-clear-chat');
    if (btnClearChat) {
        var clearConfirmTimer = null;
        btnClearChat.addEventListener('click', function () {
            if (clearConfirmTimer) {
                // Second click within 3s — execute
                clearTimeout(clearConfirmTimer);
                clearConfirmTimer = null;
                btnClearChat.textContent = 'Limpar chat';
                btnClearChat.classList.remove('confirming');
                sendCmd('clear_chat');
            } else {
                // First click — ask for confirmation
                btnClearChat.textContent = 'Confirmar?';
                btnClearChat.classList.add('confirming');
                clearConfirmTimer = setTimeout(function () {
                    clearConfirmTimer = null;
                    btnClearChat.textContent = 'Limpar chat';
                    btnClearChat.classList.remove('confirming');
                }, 3000);
            }
        });
    }

    initReplyArea();
});

// ===== Reply compose functions =====
function initReplyArea() {
    var ptTa = document.getElementById('reply-pt');
    if (!ptTa) return;
    var trTa = document.getElementById('reply-translated');

    function autoResize(el) {
        el.style.height = 'auto';
        el.style.height = Math.min(el.scrollHeight, 76) + 'px';
    }

    ptTa.addEventListener('input', function () { autoResize(ptTa); });
    if (trTa) {
        trTa.addEventListener('input', function () {
            autoResize(trTa);
            updateCharCount();
        });
    }

    ptTa.addEventListener('keydown', function (e) {
        if (e.key === 'Enter' && !e.ctrlKey && !e.shiftKey) {
            e.preventDefault();
            translateCompose();
        } else if (e.key === 'Enter' && e.ctrlKey) {
            e.preventDefault();
            startTypeToGame();
        }
    });
    if (trTa) {
        trTa.addEventListener('keydown', function (e) {
            if (e.key === 'Enter' && e.ctrlKey) {
                e.preventDefault();
                startTypeToGame();
            }
        });
    }

    var langBtns = document.querySelectorAll('.reply-lang-btn');
    for (var i = 0; i < langBtns.length; i++) {
        (function (btn) {
            btn.addEventListener('click', function () {
                _replyLang = btn.getAttribute('data-lang');
                activateLangBtn(_replyLang);
                sendCmd('chat_reply_lang_save', { lang: _replyLang });
                translateCompose();
            });
        })(langBtns[i]);
    }

    var typeBtn = document.getElementById('btn-type-game');
    if (typeBtn) typeBtn.addEventListener('click', function () { startTypeToGame(); });

    document.addEventListener('keydown', function (ev) {
        if (ev.key === 'Escape' && _typeToGameTimer) cancelTypeToGame();
    });

    activateLangBtn(_replyLang);
}

function activateLangBtn(lang) {
    var btns = document.querySelectorAll('.reply-lang-btn');
    for (var i = 0; i < btns.length; i++) {
        btns[i].classList.toggle('selected', btns[i].getAttribute('data-lang') === lang);
    }
}

function translateCompose() {
    var ptTa = document.getElementById('reply-pt');
    if (!ptTa) return;
    var text = ptTa.value.trim();
    if (!text) return;
    var trTa = document.getElementById('reply-translated');
    if (trTa) { trTa.value = '...'; trTa.style.height = 'auto'; }
    var backDiv = document.getElementById('reply-backtranslate');
    if (backDiv) { backDiv.textContent = ''; backDiv.classList.remove('visible'); }
    updateCharCount();
    updateTypeGameBtnState();
    // 15-second safety timeout — prevents "..." from staying forever
    if (_composeTrTimeout) clearTimeout(_composeTrTimeout);
    _composeTrTimeout = setTimeout(function () {
        _composeTrTimeout = null;
        showComposeTrError('sem resposta em 15s (verifique wsengine.log)', true);
    }, 15000);
    _composeRequestId++;
    sendCmd('translate_compose', { text: text, targetLang: _replyLang, requestId: _composeRequestId });
}

function handleComposeTr(msg) {
    if (msg.requestId && msg.requestId !== _composeRequestId) return;
    if (_composeTrTimeout) { clearTimeout(_composeTrTimeout); _composeTrTimeout = null; }
    if (msg.status === 'error' || msg.error) {
        showComposeTrError(msg.error || 'ambos os provedores falharam', true);
        return;
    }
    var trTa = document.getElementById('reply-translated');
    var backDiv = document.getElementById('reply-backtranslate');
    var tr = msg.text || '';
    var back = msg.back || '';
    if (trTa) {
        trTa.value = tr;
        trTa.style.height = 'auto';
        trTa.style.height = Math.min(trTa.scrollHeight, 76) + 'px';
    }
    if (backDiv) {
        if (back && back !== tr) {
            backDiv.textContent = '← ' + back;
            backDiv.classList.add('visible');
        } else {
            backDiv.textContent = '';
            backDiv.classList.remove('visible');
        }
    }
    updateCharCount();
    updateTypeGameBtnState();
}

function updateCharCount() {
    var trTa = document.getElementById('reply-translated');
    var el = document.getElementById('reply-char-count');
    if (!el) return;
    var len = trTa ? trTa.value.length : 0;
    el.textContent = len + ' / ' + _charLimit;
    el.classList.toggle('over', len > _charLimit);
    updateTypeGameBtnState();
}

function showComposeTrError(reason, showRetry) {
    var trTa = document.getElementById('reply-translated');
    var backDiv = document.getElementById('reply-backtranslate');
    if (trTa) {
        trTa.value = '⚠ falha: ' + reason;
        trTa.style.height = 'auto';
        trTa.style.height = Math.min(trTa.scrollHeight, 76) + 'px';
    }
    if (backDiv) {
        if (showRetry) {
            backDiv.innerHTML = '<button class="reply-retry-btn" onclick="translateCompose()">&#x21ba; tentar de novo</button>';
            backDiv.classList.add('visible');
        } else {
            backDiv.textContent = '';
            backDiv.classList.remove('visible');
        }
    }
    updateCharCount();
    updateTypeGameBtnState();
}

function updateTypeGameBtnState() {
    var trTa = document.getElementById('reply-translated');
    var typeBtn = document.getElementById('btn-type-game');
    if (!typeBtn || _typeToGameTimer) return;
    var text = trTa ? trTa.value : '';
    var blocked = !text.trim() || text === '...' || text.charAt(0) === '⚠';
    typeBtn.disabled = blocked;
    typeBtn.title = blocked ? 'Traduza primeiro' : 'Colocar no jogo (Ctrl+Enter)';
}

function startTypeToGame() {
    if (_typeToGameTimer) return;
    var trTa = document.getElementById('reply-translated');
    var typeBtn = document.getElementById('btn-type-game');
    if (!trTa || !typeBtn) return;
    var text = trTa.value.trim();
    if (!text) { setStatus('Nada para enviar.'); return; }
    var secs = 3;
    var capturedText = text;
    typeBtn.classList.add('counting');
    typeBtn.disabled = true;
    function tick() {
        if (secs <= 0) {
            _typeToGameTimer = null;
            typeBtn.classList.remove('counting');
            typeBtn.disabled = false;
            typeBtn.innerHTML = '&#9000; Colocar no jogo';
            sendCmd('type_to_game', { text: capturedText });
            return;
        }
        typeBtn.textContent = '⌨ Enviando em ' + secs + 's — Esc cancela';
        secs--;
        _typeToGameTimer = setTimeout(tick, 1000);
    }
    tick();
}

function cancelTypeToGame() {
    if (!_typeToGameTimer) return;
    clearTimeout(_typeToGameTimer);
    _typeToGameTimer = null;
    var typeBtn = document.getElementById('btn-type-game');
    if (typeBtn) {
        typeBtn.classList.remove('counting');
        typeBtn.disabled = false;
        typeBtn.innerHTML = '&#9000; Colocar no jogo';
    }
}

// Signal ready
sendCmd('ready');
