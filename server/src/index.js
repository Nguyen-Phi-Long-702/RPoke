const path = require('path');
require('dotenv').config({ path: path.resolve(__dirname, '../.env') });
const http = require('http');
const fs = require('fs');
const crypto = require('crypto');
const express = require('express');
const cors = require('cors');
const mongoose = require('mongoose');
const { WebSocketServer } = require('ws');

const {
  Player,
  GameEvent,
  ActivityCategory,
  SevenDayGift,
  Announcement,
  ServerMail,
  ShopGood,
  ChatMessage,
  BattleLog,
} = require('./models');

const PORT = Number(process.env.PORT || 5000);
const MONGODB_URI = (process.env.MONGODB_URI || '').trim();

const app = express();
app.use(cors({ origin: process.env.CORS_ORIGIN || '*' }));
app.use(express.json({ limit: '5mb' }));
app.use((err, req, res, next) => {
  if (err && err.type === 'entity.parse.failed') {
    return res.status(400).json({ ok: false, error: 'Malformed JSON body' });
  }
  return next(err);
});

const ADMIN_API_KEY = (process.env.ADMIN_API_KEY || '').trim();
function isValidAdminKey(provided) {
  if (!ADMIN_API_KEY || !provided) return false;
  const a = Buffer.from(String(provided).trim());
  const b = Buffer.from(ADMIN_API_KEY);
  if (a.length !== b.length) return false;
  try {
    return crypto.timingSafeEqual(a, b);
  } catch {
    return false;
  }
}
function isAuthorizedAdmin(req) {
  if (!ADMIN_API_KEY) return true;
  return isValidAdminKey(req.headers['x-admin-key']);
}
function safeTokenEqual(a, b) {
  if (!a || !b) return false;
  const bufA = Buffer.from(String(a));
  const bufB = Buffer.from(String(b));
  if (bufA.length !== bufB.length) return false;
  try {
    return crypto.timingSafeEqual(bufA, bufB);
  } catch {
    return false;
  }
}
function requireAdminAuth(req, res, next) {
  if (isAuthorizedAdmin(req)) return next();
  return res.status(401).json({ ok: false, error: 'Unauthorized admin request' });
}

// Load Authentic Pokedaichien Reference Catalogs from Unity Resources/
const UNITY_RES_DIR = path.resolve(__dirname, '../../Assets/Resources');

function loadJsonSafe(relPath, fallback) {
  try {
    const full = path.join(UNITY_RES_DIR, relPath);
    if (fs.existsSync(full)) {
      return JSON.parse(fs.readFileSync(full, 'utf8'));
    }
  } catch (err) {
    console.warn(`[Catalog] Could not load ${relPath}:`, err.message);
  }
  return fallback;
}

const pokedexDb = loadJsonSafe('Pokedex/pokedex_database.json', { monsters: [], dynamax: [] });
const bagDb = loadJsonSafe('GameData/bag_database.json', { items: [], chests: [] });
const stickersDb = loadJsonSafe('GameData/stickers_database.json', { items: [] });
const menuDb = loadJsonSafe('GameData/menu_database.json', { events: [], mails: [], shopGoods: [] });
const activitiesDb = loadJsonSafe('GameData/activities_database.json', { activities: [] });
const sevenDayDb = loadJsonSafe('GameData/seven_day_gift_database.json', { days: [] });
const storyQuestsDb = loadJsonSafe('GameData/story_quests_database.json', { quests: [], chapters: [], legendBosses: [] });
const skillsProDb = loadJsonSafe('GameData/skills_pro_database.json', { petSkills: [] });
const characterExtraDb = loadJsonSafe('GameData/character_extra_database.json', { titles: [] });

const validTitleIdSet = new Set();
for (const t of characterExtraDb.titles || []) {
  const tid = Number(t && (t.id || t.titleId));
  if (Number.isFinite(tid) && tid > 0) validTitleIdSet.add(tid);
}

const petIconById = new Map();
for (const ps of skillsProDb.petSkills || []) {
  if (ps && ps.petId && ps.iconKey) {
    petIconById.set(Number(ps.petId), String(ps.iconKey));
  }
}

const bagUidById = new Map();
const bagUidByName = new Map();
const bagUidSet = new Set();
const bagDupNumericIds = new Set();
for (const it of bagDb.items || []) {
  if (!it || !it.uid) continue;
  const uid = String(it.uid);
  bagUidSet.add(uid);
  const nm = String(it.name || '').trim().toLowerCase();
  if (nm && !bagUidByName.has(nm)) bagUidByName.set(nm, uid);
  const numId = Number(it.id);
  if (Number.isFinite(numId) && numId > 0) {
    if (bagUidById.has(numId) && bagUidById.get(numId) !== uid) {
      bagDupNumericIds.add(numId);
    } else {
      bagUidById.set(numId, uid);
    }
  }
}

function sanitizeBagKey(rawKey) {
  const cleaned = String(rawKey || '')
    .trim()
    .replace(/[.$]/g, '_')
    .replace(/[\r\n\0]/g, '')
    .slice(0, 80);
  if (!cleaned) return null;
  const lower = cleaned.toLowerCase();
  if (lower === '__proto__' || lower === 'constructor' || lower === 'prototype') return null;
  return cleaned;
}

function resolveBagUid(itemId) {
  if (itemId === undefined || itemId === null) return null;
  const raw = String(itemId).trim();
  if (bagUidSet.has(raw)) return raw;
  const numId = Number(raw);
  if (Number.isFinite(numId) && bagUidById.has(numId)) return bagUidById.get(numId);
  const byName = bagUidByName.get(raw.toLowerCase());
  if (byName) return byName;
  return null;
}

function sanitizeActivityTasks(rawTasks) {
  if (!Array.isArray(rawTasks)) return [];
  return rawTasks.slice(0, 100).map((t, idx) => ({
    taskId: safeInt(t && t.taskId, 1, 9999999, idx + 1),
    title: String((t && t.title) || '').trim().slice(0, 120),
    cond1: safeInt(t && t.cond1, 0, 999999999, 0),
    cond2: safeInt(t && t.cond2, 0, 999999999, 0),
    target: safeInt(t && t.target, 1, 999999999, 1),
    rewards: Array.isArray(t && t.rewards)
      ? t.rewards.slice(0, 20).map((rw) => ({
          rewardType: safeInt(rw && rw.rewardType, 0, 10, 2),
          rewardId: safeInt(rw && rw.rewardId, 0, 9999999, 1),
          name: String((rw && rw.name) || 'Reward').trim().slice(0, 80),
          num: safeInt(rw && rw.num, 1, 9999999, 1),
          quality: safeInt(rw && rw.quality, 1, 6, 3),
          iconKey: String((rw && rw.iconKey) || 'icon_zuanshi').trim().slice(0, 180),
        }))
      : [],
  }));
}

async function nextNumericId(Model, floor = 10000) {
  const top = await Model.findOne().sort({ id: -1 }).select('id').lean();
  const base = top && Number.isFinite(Number(top.id)) ? Number(top.id) : floor;
  return Math.max(floor, base + 1);
}

function formatActivity(doc) {
  const o = doc.toObject ? doc.toObject() : doc;
  return {
    _id: String(o._id),
    serverId: String(o._id),
    id: safeInt(o.id, 0, 99999999, 0),
    type: o.type || 'ECharge',
    name: o.name || '',
    desc: o.desc || '',
    bannerKey: o.bannerKey || 'default',
    isPermanent: Boolean(o.isPermanent),
    spanMinutes: safeInt(o.spanMinutes, 0, 5256000, 0),
    sortOrder: safeInt(o.sortOrder, 0, 9999, 0),
    isActive: o.isActive !== false,
    tasks: sanitizeActivityTasks(o.tasks),
    createdAt: o.createdAt,
    updatedAt: o.updatedAt,
  };
}

function formatAnnouncement(doc) {
  const o = doc.toObject ? doc.toObject() : doc;
  return {
    _id: String(o._id),
    serverId: String(o._id),
    title: o.title || '',
    content: o.content || '',
    priority: o.priority || 'Important',
    active: Boolean(o.active),
    createdAt: o.createdAt,
    updatedAt: o.updatedAt,
  };
}

function formatShopGood(doc) {
  const o = doc.toObject ? doc.toObject() : doc;
  return {
    _id: String(o._id),
    serverId: String(o._id),
    id: safeInt(o.id, 0, 99999999, 0),
    itemId: safeInt(o.itemId, 0, 99999999, 10001),
    name: o.name || '',
    coin: safeInt(o.coin, 0, 999999999, 0),
    rmb: safeInt(o.rmb, 0, 99999999, 0),
    pvp: safeInt(o.pvp, 0, 99999999, 0),
    guild: safeInt(o.guild, 0, 99999999, 0),
    iconKey: o.iconKey || '',
    isActive: o.isActive !== false,
    createdAt: o.createdAt,
    updatedAt: o.updatedAt,
  };
}

// Serialization helpers ensuring Unity JsonUtility compatibility (serverId + formatted timestamps)
function formatEvent(doc) {
  const o = doc.toObject ? doc.toObject() : doc;
  return {
    _id: String(o._id),
    serverId: String(o._id),
    id: o.id || 0,
    name: o.name || '',
    desc: o.desc || '',
    type: o.type || 'ECarnival',
    bannerType: o.bannerType || 'Festival',
    rewardDiamonds: Number(o.rewardDiamonds || 0),
    rewardGold: Number(o.rewardGold || 0),
    rewardStamina: Number(o.rewardStamina || 0),
    rewardItemName: o.rewardItemName || '',
    rewardItemCount: Number(o.rewardItemCount || 0),
    startTime: o.startTime || '',
    endTime: o.endTime || '',
    isActive: Boolean(o.isActive),
    createdAt: o.createdAt,
    updatedAt: o.updatedAt,
  };
}

function formatMail(doc) {
  const o = doc.toObject ? doc.toObject() : doc;
  return {
    _id: String(o._id),
    serverId: String(o._id),
    id: o.id || 0,
    targetAccountCode: o.targetAccountCode || 'ALL',
    title: o.title || '',
    sender: o.sender || 'Dr.Syca',
    content: o.content || '',
    attSummary: o.attSummary || '',
    rewardDiamonds: Number(o.rewardDiamonds || 0),
    rewardGold: Number(o.rewardGold || 0),
    createdAt: o.createdAt,
  };
}

function formatChat(doc) {
  const o = doc.toObject ? doc.toObject() : doc;
  const dt = o.createdAt ? new Date(o.createdAt) : new Date();
  const hhmm = `${String(dt.getUTCHours()).padStart(2, '0')}:${String(dt.getUTCMinutes()).padStart(2, '0')}`;
  return {
    _id: String(o._id),
    accountCode: o.accountCode || '',
    channel: o.channel || 'World',
    senderName: o.senderName || 'Trainer',
    senderLevel: safeInt(o.senderLevel, 1, 200, 30),
    senderVip: safeInt(o.senderVip, 0, 20, 0),
    message: o.message || '',
    createdAt: hhmm,
    isoTime: o.createdAt,
  };
}

async function buildRankingsList(limit = 50) {
  const players = await Player.find({ isBanned: { $ne: true } })
    .select('accountCode trainerName level vipLevel combatPower pokedexCount guildName signaturePokemon')
    .sort({ combatPower: -1, level: -1 })
    .limit(limit)
    .lean();

  return players.map((p, idx) => ({
    rank: idx + 1,
    accountCode: p.accountCode,
    trainerName: p.trainerName,
    level: p.level,
    vipLevel: p.vipLevel,
    combatPower: p.combatPower,
    pokedexCount: Number(p.pokedexCount ?? 0),
    guildName: p.guildName || 'Hector League',
    signaturePokemon: p.signaturePokemon || 'Mega Charizard X',
  }));
}

// HTTP + WebSocket Server
const server = http.createServer(app);
const wss = new WebSocketServer({ server, path: '/ws' });

function broadcastWs(type, message = '') {
  const payload = JSON.stringify({ type, message, timestamp: new Date().toISOString() });
  for (const client of wss.clients) {
    if (client.readyState === 1) {
      try {
        client.send(payload);
      } catch {
        // Socket closed concurrently between readyState check and send
      }
    }
  }
}

wss.on('connection', (ws) => {
  ws.isAlive = true;
  ws.on('pong', () => {
    ws.isAlive = true;
  });
  ws.send(JSON.stringify({ type: 'connected', message: 'Connected to PokeMaster Game Server' }));
});

const wsHeartbeatInterval = setInterval(() => {
  for (const client of wss.clients) {
    if (client.isAlive === false) {
      try { client.terminate(); } catch {}
      continue;
    }
    client.isAlive = false;
    try { client.ping(); } catch {}
  }
}, 30000);
wss.on('close', () => clearInterval(wsHeartbeatInterval));

// Seed initial authentic Pokedaichien records into MongoDB if collections are empty
async function seedInitialDatabaseIfEmpty() {
  const eventCount = await GameEvent.countDocuments();
  if (eventCount === 0) {
    const seedEvents = (menuDb.events || []).slice(0, 12).map((ev, idx) => ({
      id: ev.id || idx + 1,
      name: ev.name || `Event #${idx + 1}`,
      desc: ev.desc || 'Authentic Pokedaichien server event.',
      type: ev.type || 'ECarnival',
      bannerType: idx % 2 === 0 ? 'Carnival' : 'Sprint',
      rewardDiamonds: 200 + (idx % 4) * 100,
      rewardGold: 25000 + (idx % 5) * 10000,
      rewardStamina: idx % 3 === 0 ? 60 : 0,
      rewardItemName: idx % 2 === 0 ? 'Mega Evolve Stone' : 'Breakthrough Card',
      rewardItemCount: 10,
      startTime: new Date().toISOString().slice(0, 10),
      endTime: '2027-12-31',
      isActive: true,
    }));
    if (seedEvents.length > 0) {
      await GameEvent.insertMany(seedEvents);
      console.log(`[Seed] Inserted ${seedEvents.length} authentic Events into MongoDB.`);
    }
  }

  const actCount = await ActivityCategory.countDocuments();
  if (actCount === 0 && Array.isArray(activitiesDb.activities) && activitiesDb.activities.length > 0) {
    const seedActs = activitiesDb.activities.map((a, idx) => ({
      id: Number(a.id || idx + 1),
      type: a.type || 'ECharge',
      name: a.name || `Activity #${idx + 1}`,
      desc: a.desc || '',
      bannerKey: a.bannerKey || 'default',
      isPermanent: Boolean(a.isPermanent),
      spanMinutes: Number(a.spanMinutes || 0),
      sortOrder: idx,
      isActive: true,
      tasks: Array.isArray(a.tasks) ? a.tasks : [],
    }));
    await ActivityCategory.insertMany(seedActs);
    console.log(`[Seed] Inserted ${seedActs.length} authentic Exciting Activities into MongoDB.`);
  }

  const sdgCount = await SevenDayGift.countDocuments();
  if (sdgCount === 0 && Array.isArray(sevenDayDb.days) && sevenDayDb.days.length > 0) {
    await SevenDayGift.insertMany(sevenDayDb.days);
    console.log(`[Seed] Inserted ${sevenDayDb.days.length} authentic 7-Days Gift days into MongoDB.`);
  }

  const annCount = await Announcement.countDocuments();
  if (annCount === 0) {
    await Announcement.insertMany([
      {
        title: 'Hector City & Neo Town Official Server Live',
        content: 'All 942 Pokémon, 50 Dynamax forms, 316 Overlord/Resonant Stickers, and 5,893 Bag items are synchronized live with MongoDB.',
        priority: 'Important',
        active: true,
      },
      {
        title: 'Dynamax & Synergy Resonance Awakening',
        content: 'Challenge Legend Bosses and participate in Carnival Events to awaken Overlord & Resonant Pokémon!',
        priority: 'Event',
        active: true,
      },
    ]);
    console.log('[Seed] Inserted default Announcements into MongoDB.');
  }

  const mailCount = await ServerMail.countDocuments();
  if (mailCount === 0) {
    const seedMails = (menuDb.mails || []).slice(0, 8).map((m) => ({
      id: m.id || 0,
      targetAccountCode: 'ALL',
      title: m.title || 'Professor Sycamore Gift',
      sender: m.sender || 'Dr.Syca',
      content: m.content || 'Welcome to the world of Pokémon! Claim your supplies.',
      attSummary: m.attSummary || 'Mega Evolve Stone x10',
      rewardDiamonds: 250,
      rewardGold: 30000,
    }));
    if (seedMails.length > 0) {
      await ServerMail.insertMany(seedMails);
      console.log(`[Seed] Inserted ${seedMails.length} authentic System Mails into MongoDB.`);
    }
  }

  const shopCount = await ShopGood.countDocuments();
  if (shopCount === 0) {
    const seedGoods = (menuDb.shopGoods || []).slice(0, 24).map((g) => ({
      id: g.id || 0,
      itemId: g.itemId || 10001,
      name: g.name || 'Item',
      coin: g.coin || 0,
      rmb: g.rmb || 0,
      pvp: g.pvp || 0,
      guild: g.guild || 0,
      iconKey: g.iconKey || '',
      isActive: true,
    }));
    if (seedGoods.length > 0) {
      await ShopGood.insertMany(seedGoods);
      console.log(`[Seed] Inserted ${seedGoods.length} authentic Shop Goods into MongoDB.`);
    }
  }

  const playerCount = await Player.countDocuments();
  if (playerCount === 0) {
    await Player.insertMany([
      {
        accountCode: 'CHAMP#0001',
        trainerName: 'Red_Champion',
        level: 85,
        vipLevel: 15,
        diamonds: 68500,
        gold: 2450000,
        combatPower: 1485200,
        pokedexCount: 612,
        guildName: 'Indigo Plateau',
        signaturePokemon: 'Dynamax Overlord Rayquaza',
      },
      {
        accountCode: 'CHAMP#0002',
        trainerName: 'Cynthia_Sinnoh',
        level: 82,
        vipLevel: 14,
        diamonds: 52400,
        gold: 1980000,
        combatPower: 1362940,
        pokedexCount: 548,
        guildName: 'Sinnoh Elite',
        signaturePokemon: 'Resonant White Kyurem',
      },
      {
        accountCode: 'CHAMP#0003',
        trainerName: 'Steven_Stone',
        level: 79,
        vipLevel: 12,
        diamonds: 41200,
        gold: 1650000,
        combatPower: 1210800,
        pokedexCount: 490,
        guildName: 'Devon Corp',
        signaturePokemon: 'Mega Aggron',
      },
    ]);
    console.log('[Seed] Inserted top Champion Trainers into MongoDB.');
  }
}

// ============================================================================
// REST API ROUTES
// ============================================================================

let activeMongoMode = 'Connecting';

app.get('/api/health', (req, res) => {
  res.json({
    ok: true,
    mongoConnected: mongoose.connection.readyState === 1,
    mongoMode: activeMongoMode,
    database: mongoose.connection.name,
    wsClients: wss.clients.size,
    uptimeSeconds: Math.round(process.uptime()),
  });
});

app.get('/api/stats/dashboard', requireAdminAuth, async (req, res) => {
  try {
    const [
      totalPlayers,
      activeEvents,
      totalEvents,
      totalMails,
      totalShopGoods,
      totalAnnouncements,
      totalChatMessages,
      recentPlayers,
      liveEvents,
    ] = await Promise.all([
      Player.countDocuments(),
      GameEvent.countDocuments({ isActive: true }),
      GameEvent.countDocuments(),
      ServerMail.countDocuments(),
      ShopGood.countDocuments(),
      Announcement.countDocuments(),
      ChatMessage.countDocuments(),
      Player.find().sort({ updatedAt: -1 }).limit(8).select('-passwordHash -passwordSalt -authToken').lean(),
      GameEvent.find().sort({ createdAt: -1 }).limit(8).lean(),
    ]);

    res.json({
      ok: true,
      metrics: {
        totalPlayers,
        activeEvents,
        totalEvents,
        totalMails,
        totalShopGoods,
        totalAnnouncements,
        totalChatMessages,
        wsClients: wss.clients.size,
        catalogPokemon: (pokedexDb.monsters || []).length,
        catalogDynamax: (pokedexDb.dynamax || []).length,
        catalogBagItems: (bagDb.items || []).length,
        catalogStickers: (stickersDb.items || []).length,
      },
      recentPlayers: recentPlayers.map(sanitizePlayer),
      liveEvents: liveEvents.map(formatEvent),
    });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

// --- Unity Client Bootstrap & Sync ---
app.post('/api/client/bootstrap', async (req, res) => {
  try {
    const b = req.body || {};
    const rawCode = b.accountCode !== undefined ? String(b.accountCode).trim() : 'PM#DEFAULT';
    if (!rawCode || rawCode.length > 64) {
      return res.status(400).json({ ok: false, error: 'accountCode must be 1-64 characters' });
    }
    const accountCode = rawCode;

    let player = await Player.findOne({ accountCode });
    if (!player) {
      try {
        player = await Player.create({
          accountCode,
          trainerName: String(b.trainerName || 'AshKetchum').trim().slice(0, 32) || 'AshKetchum',
          level: 30,
          expMax: 2600,
          vipLevel: 0,
          diamonds: 10435,
          gold: 47420,
          stamina: 100,
          maxStamina: 100,
          combatPower: 284650,
          pokedexCount: 0,
          firstLoginAt: new Date(),
          guildName: String(b.guildName || 'Hector League').trim().slice(0, 40) || 'Hector League',
        });
        broadcastWs('rankings_updated', '');
      } catch (createErr) {
        if (createErr && createErr.code === 11000) {
          player = await Player.findOne({ accountCode });
        } else {
          throw createErr;
        }
      }
    }
    if (!player) {
      return res.status(500).json({ ok: false, error: 'Failed to load player profile' });
    }

    if (player.passwordHash) {
      const authHeader = String(req.headers.authorization || '');
      const token = authHeader.startsWith('Bearer ') ? authHeader.slice(7).trim() : '';
      if (!token || !player.authToken || !safeTokenEqual(token, player.authToken)) {
        return res.status(401).json({ ok: false, error: 'Authentication token required' });
      }
    }

    if (player.isBanned) {
      return res.status(403).json({ ok: false, error: 'Account is suspended by Administrator.' });
    }

    const [events, activities, announcements, mails, shopGoods, rankings, chatDocs] = await Promise.all([
      GameEvent.find({ isActive: true }).sort({ createdAt: -1 }).lean(),
      ActivityCategory.find({ isActive: true }).sort({ sortOrder: 1, id: 1 }).lean(),
      Announcement.find({ active: true }).sort({ createdAt: -1 }).lean(),
      ServerMail.find({ $or: [{ targetAccountCode: 'ALL' }, { targetAccountCode: accountCode }] })
        .sort({ createdAt: -1 })
        .limit(40)
        .lean(),
      ShopGood.find({ isActive: true }).sort({ createdAt: -1 }).limit(100).lean(),
      buildRankingsList(30),
      ChatMessage.find().sort({ createdAt: -1 }).limit(40).lean(),
    ]);

    res.json({
      ok: true,
      player: sanitizePlayer(player),
      events: events.map(formatEvent),
      activities: activities.map(formatActivity),
      announcements: announcements.map(formatAnnouncement),
      mails: mails.map(formatMail),
      shopGoods: shopGoods.map(formatShopGood),
      rankings,
      chat: chatDocs.map(formatChat),
    });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.post('/api/client/sync', async (req, res) => {
  try {
    const b = req.body || {};
    const player = await resolvePlayerFromRequest(req, res);
    if (!player) return;

    // Only allow client to sync safe profile/cosmetic fields; currencies, level, VIP, and claimedKeys are server-authoritative!
    const setFields = {};
    if (b.trainerName !== undefined) {
      const cleanName = String(b.trainerName).trim().slice(0, 32);
      if (cleanName) setFields.trainerName = cleanName;
    }
    if (b.guildName !== undefined) {
      const cleanGuild = String(b.guildName).trim().slice(0, 40);
      if (cleanGuild) setFields.guildName = cleanGuild;
    }
    if (b.activeMountName !== undefined) {
      setFields.activeMountName = String(b.activeMountName).trim().slice(0, 64);
    }
    if (b.activeCompanionPetId !== undefined) {
      const compId = safeInt(b.activeCompanionPetId, 0, 9999999, 0);
      if (compId === 0 || (Array.isArray(player.ownedPetIds) && player.ownedPetIds.includes(compId))) {
        setFields.activeCompanionPetId = compId;
      }
    }
    if (b.equippedTitleId !== undefined) {
      const titleId = safeInt(b.equippedTitleId, 0, 9999999, 0);
      if (titleId === 0 || (Array.isArray(player.unlockedTitles) && player.unlockedTitles.includes(titleId))) {
        setFields.equippedTitleId = titleId;
      }
    }

    if (Object.keys(setFields).length === 0) {
      return res.json({ ok: true, player: sanitizePlayer(player) });
    }

    const updated = await Player.findByIdAndUpdate(
      player._id,
      { $set: setFields },
      { new: true }
    );
    res.json({ ok: true, player: sanitizePlayer(updated) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.post('/api/client/chat', async (req, res) => {
  try {
    const b = req.body || {};
    const msg = String(b.message || '').trim().slice(0, 300);
    if (!msg) {
      return res.status(400).json({ ok: false, error: 'Empty message' });
    }
    const accountCode = String(b.accountCode || '').trim().slice(0, 64);
    const isAdminHeader = isValidAdminKey(req.headers['x-admin-key']);
    let senderName = String(b.senderName || 'Trainer').trim().slice(0, 32);
    let senderLevel = 1;
    let senderVip = 0;

    if (accountCode) {
      const sender = await Player.findOne({ accountCode }).select('isBanned trainerName level vipLevel passwordHash authToken').lean();
      if (sender && sender.isBanned) {
        return res.status(403).json({ ok: false, error: 'Account is banned' });
      }
      if (sender) {
        const authHeader = String(req.headers.authorization || '');
        const token = authHeader.startsWith('Bearer ') ? authHeader.slice(7).trim() : '';
        if (sender.passwordHash && (!token || !sender.authToken || !safeTokenEqual(token, sender.authToken)) && !isAdminHeader) {
          return res.status(401).json({ ok: false, error: 'Authentication required' });
        }
        senderName = sender.trainerName || senderName;
        senderLevel = safeInt(sender.level, 1, 200, 1);
        senderVip = safeInt(sender.vipLevel, 0, 20, 0);
      }
    } else if (isAdminHeader) {
      senderLevel = safeInt(b.senderLevel, 1, 200, 100);
      senderVip = safeInt(b.senderVip, 0, 20, 20);
    }
    const allowedChannels = isAdminHeader ? ['World', 'Guild', 'System'] : ['World', 'Guild'];
    const channel = allowedChannels.includes(b.channel) ? b.channel : 'World';
    const created = await ChatMessage.create({
      accountCode,
      channel,
      senderName,
      senderLevel,
      senderVip,
      message: msg,
    });
    broadcastWs('chat_message', '');
    res.json({ ok: true, chatMessage: formatChat(created) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

// --- Events CRUD (Web Admin <-> MongoDB <-> Unity Client) ---
app.get('/api/events', async (req, res) => {
  try {
    if (req.query.all === 'true' && !isAuthorizedAdmin(req)) {
      return res.status(401).json({ ok: false, error: 'Unauthorized admin request' });
    }
    const filter = req.query.all === 'true' ? {} : { isActive: true };
    const docs = await GameEvent.find(filter).sort({ createdAt: -1 }).lean();
    res.json({ ok: true, events: docs.map(formatEvent) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.post('/api/events', requireAdminAuth, async (req, res) => {
  try {
    const b = req.body || {};
    if (!b.name || !String(b.name).trim()) {
      return res.status(400).json({ ok: false, error: 'Event name is required' });
    }
    const newId = b.id !== undefined ? safeInt(b.id, 1, 99999999, 0) : 0;
    const doc = await GameEvent.create({
      id: newId > 0 ? newId : await nextNumericId(GameEvent, 1000),
      name: String(b.name).trim().slice(0, 120),
      desc: String(b.desc || '').trim().slice(0, 1000),
      type: String(b.type || 'ECarnival').slice(0, 64),
      bannerType: String(b.bannerType || 'Festival').slice(0, 64),
      rewardDiamonds: safeInt(b.rewardDiamonds, 0, 1000000, 300),
      rewardGold: safeInt(b.rewardGold, 0, 999999999, 50000),
      rewardStamina: safeInt(b.rewardStamina, 0, 9999, 0),
      rewardItemName: String(b.rewardItemName || '').trim().slice(0, 120),
      rewardItemCount: safeInt(b.rewardItemCount, 0, 9999, 0),
      startTime: String(b.startTime || new Date().toISOString().slice(0, 10)).slice(0, 32),
      endTime: String(b.endTime || '2027-12-31').slice(0, 32),
      isActive: b.isActive !== undefined ? Boolean(b.isActive) : true,
    });
    broadcastWs('events_updated', `New Server Event Live: ${doc.name}!`);
    res.status(201).json({ ok: true, event: formatEvent(doc) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.put('/api/events/:id', requireAdminAuth, async (req, res) => {
  try {
    if (!mongoose.Types.ObjectId.isValid(req.params.id)) {
      return res.status(400).json({ ok: false, error: 'Invalid event ID' });
    }
    const b = req.body || {};
    const update = {};
    if (b.name !== undefined) update.name = String(b.name).trim().slice(0, 120);
    if (b.desc !== undefined) update.desc = String(b.desc).trim().slice(0, 1000);
    if (b.type !== undefined) update.type = String(b.type).slice(0, 64);
    if (b.bannerType !== undefined) update.bannerType = String(b.bannerType).slice(0, 64);
    if (b.rewardDiamonds !== undefined) update.rewardDiamonds = safeInt(b.rewardDiamonds, 0, 1000000, 0);
    if (b.rewardGold !== undefined) update.rewardGold = safeInt(b.rewardGold, 0, 999999999, 0);
    if (b.rewardStamina !== undefined) update.rewardStamina = safeInt(b.rewardStamina, 0, 9999, 0);
    if (b.rewardItemName !== undefined) update.rewardItemName = String(b.rewardItemName).trim().slice(0, 120);
    if (b.rewardItemCount !== undefined) update.rewardItemCount = safeInt(b.rewardItemCount, 0, 9999, 0);
    if (b.startTime !== undefined) update.startTime = String(b.startTime).slice(0, 32);
    if (b.endTime !== undefined) update.endTime = String(b.endTime).slice(0, 32);
    if (b.isActive !== undefined) update.isActive = Boolean(b.isActive);

    const doc = await GameEvent.findByIdAndUpdate(req.params.id, { $set: update }, { new: true });
    if (!doc) return res.status(404).json({ ok: false, error: 'Event not found' });
    broadcastWs('events_updated', `Server Event Updated: ${doc.name}`);
    res.json({ ok: true, event: formatEvent(doc) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.delete('/api/events/:id', requireAdminAuth, async (req, res) => {
  try {
    if (!mongoose.Types.ObjectId.isValid(req.params.id)) return res.status(400).json({ ok: false, error: 'Invalid event ID' });
    await GameEvent.findByIdAndDelete(req.params.id);
    broadcastWs('events_updated', '');
    res.json({ ok: true });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

// --- Exciting Activities Full CRUD (Categories, Banners, Tasks & Rewards) ---
app.get('/api/activities', async (req, res) => {
  try {
    if (req.query.all === 'true' && !isAuthorizedAdmin(req)) {
      return res.status(401).json({ ok: false, error: 'Unauthorized admin request' });
    }
    const filter = req.query.all === 'true' ? {} : { isActive: true };
    const docs = await ActivityCategory.find(filter).sort({ sortOrder: 1, id: 1 }).lean();
    res.json({ ok: true, activities: docs.map(formatActivity) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.post('/api/activities', requireAdminAuth, async (req, res) => {
  try {
    const b = req.body || {};
    if (!b.name || !String(b.name).trim()) {
      return res.status(400).json({ ok: false, error: 'Activity category name is required' });
    }
    const count = await ActivityCategory.countDocuments();
    const newId = b.id !== undefined ? safeInt(b.id, 1, 99999999, 0) : 0;
    const doc = await ActivityCategory.create({
      id: newId > 0 ? newId : await nextNumericId(ActivityCategory, 5000),
      type: String(b.type || 'ECharge').slice(0, 64),
      name: String(b.name).trim().slice(0, 120),
      desc: String(b.desc || '').trim().slice(0, 1000),
      bannerKey: String(b.bannerKey || 'default').slice(0, 120),
      isPermanent: b.isPermanent !== undefined ? Boolean(b.isPermanent) : true,
      spanMinutes: safeInt(b.spanMinutes, 0, 5256000, 0),
      sortOrder: b.sortOrder !== undefined ? safeInt(b.sortOrder, 0, 9999, count) : count,
      isActive: b.isActive !== undefined ? Boolean(b.isActive) : true,
      tasks: sanitizeActivityTasks(b.tasks),
    });
    broadcastWs('activities_updated', `Exciting Activity Added: ${doc.name}`);
    res.status(201).json({ ok: true, activity: formatActivity(doc) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.put('/api/activities/:id', requireAdminAuth, async (req, res) => {
  try {
    if (!mongoose.Types.ObjectId.isValid(req.params.id)) return res.status(400).json({ ok: false, error: 'Invalid activity ID' });
    const b = req.body || {};
    const update = {};
    if (b.name !== undefined) update.name = String(b.name).trim().slice(0, 120);
    if (b.type !== undefined) update.type = String(b.type).slice(0, 64);
    if (b.desc !== undefined) update.desc = String(b.desc).slice(0, 1000);
    if (b.bannerKey !== undefined) update.bannerKey = String(b.bannerKey || 'default').slice(0, 120);
    if (b.isPermanent !== undefined) update.isPermanent = Boolean(b.isPermanent);
    if (b.spanMinutes !== undefined) update.spanMinutes = safeInt(b.spanMinutes, 0, 5256000, 0);
    if (b.sortOrder !== undefined) update.sortOrder = safeInt(b.sortOrder, 0, 9999, 0);
    if (b.isActive !== undefined) update.isActive = Boolean(b.isActive);
    if (Array.isArray(b.tasks)) update.tasks = sanitizeActivityTasks(b.tasks);

    const doc = await ActivityCategory.findByIdAndUpdate(req.params.id, { $set: update }, { new: true });
    if (!doc) return res.status(404).json({ ok: false, error: 'Activity not found' });
    broadcastWs('activities_updated', `Exciting Activity Updated: ${doc.name}`);
    res.json({ ok: true, activity: formatActivity(doc) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.delete('/api/activities/:id', requireAdminAuth, async (req, res) => {
  try {
    if (!mongoose.Types.ObjectId.isValid(req.params.id)) return res.status(400).json({ ok: false, error: 'Invalid activity ID' });
    await ActivityCategory.findByIdAndDelete(req.params.id);
    broadcastWs('activities_updated', 'Exciting Activity Removed');
    res.json({ ok: true });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.post('/api/activities/reset-defaults', requireAdminAuth, async (req, res) => {
  try {
    await ActivityCategory.deleteMany({});
    const seedActs = (activitiesDb.activities || []).map((a, idx) => ({
      id: Number(a.id || idx + 1),
      type: a.type || 'ECharge',
      name: a.name || `Activity #${idx + 1}`,
      desc: a.desc || '',
      bannerKey: a.bannerKey || 'default',
      isPermanent: Boolean(a.isPermanent),
      spanMinutes: Number(a.spanMinutes || 0),
      sortOrder: idx,
      isActive: true,
      tasks: Array.isArray(a.tasks) ? a.tasks : [],
    }));
    if (seedActs.length > 0) await ActivityCategory.insertMany(seedActs);
    const docs = await ActivityCategory.find().sort({ sortOrder: 1, id: 1 }).lean();
    broadcastWs('activities_updated', 'Exciting Activities restored to defaults');
    res.json({ ok: true, activities: docs.map(formatActivity) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

// --- 7-Days Gift (Claim Mew) CRUD ---
app.get('/api/seven-day-gift', async (req, res) => {
  try {
    const docs = await SevenDayGift.find().sort({ day: 1 }).lean();
    res.json({ ok: true, days: docs });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.put('/api/seven-day-gift/:day', requireAdminAuth, async (req, res) => {
  try {
    const dayNum = safeInt(req.params.day, 1, 7, 0);
    if (!dayNum) return res.status(400).json({ ok: false, error: 'Day must be an integer between 1 and 7' });
    const b = req.body || {};
    const update = {
      day: dayNum,
      label: String(b.label || `Day ${dayNum}`).trim().slice(0, 64),
      rewards: Array.isArray(b.rewards)
        ? b.rewards.slice(0, 12).map((rw) => ({
            rewardType: safeInt(rw && rw.rewardType, 0, 10, 0),
            rewardId: safeInt(rw && rw.rewardId, 0, 9999999, 1),
            name: String((rw && rw.name) || 'Reward').trim().slice(0, 80),
            num: safeInt(rw && rw.num, 1, 9999999, 1),
            quality: safeInt(rw && rw.quality, 1, 6, 3),
            iconKey: String((rw && rw.iconKey) || '').trim().slice(0, 180),
            hasBlueFlame: Boolean(rw && rw.hasBlueFlame),
          }))
        : [],
    };
    const doc = await SevenDayGift.findOneAndUpdate(
      { day: dayNum },
      { $set: update },
      { new: true, upsert: true }
    );
    broadcastWs('seven_day_gift_updated', `7-Days Gift (Day ${dayNum}) Updated!`);
    res.json({ ok: true, day: doc });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.post('/api/seven-day-gift/reset-defaults', requireAdminAuth, async (req, res) => {
  try {
    await SevenDayGift.deleteMany({});
    if (Array.isArray(sevenDayDb.days) && sevenDayDb.days.length > 0) {
      await SevenDayGift.insertMany(sevenDayDb.days);
    }
    const docs = await SevenDayGift.find().sort({ day: 1 }).lean();
    broadcastWs('seven_day_gift_updated', '7-Days Gift restored to UPK defaults');
    res.json({ ok: true, days: docs });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

// --- Players Management (Web Admin <-> MongoDB <-> Unity Client) ---
app.get('/api/players', requireAdminAuth, async (req, res) => {
  try {
    const rawQ = String(req.query.q || '').trim().slice(0, 64);
    const escaped = rawQ.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
    const filter = escaped
      ? {
          $or: [
            { trainerName: { $regex: escaped, $options: 'i' } },
            { accountCode: { $regex: escaped, $options: 'i' } },
            { guildName: { $regex: escaped, $options: 'i' } },
          ],
        }
      : {};
    const players = await Player.find(filter)
      .select('-passwordHash -passwordSalt -authToken')
      .sort({ updatedAt: -1 })
      .limit(200)
      .lean();
    res.json({ ok: true, players: players.map(sanitizePlayer) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.put('/api/players/:id', requireAdminAuth, async (req, res) => {
  try {
    if (!mongoose.Types.ObjectId.isValid(req.params.id)) {
      return res.status(400).json({ ok: false, error: 'Invalid player ID' });
    }
    const b = req.body || {};
    const update = {};
    if (b.trainerName !== undefined) update.trainerName = String(b.trainerName).trim().slice(0, 32);
    if (b.level !== undefined) update.level = safeInt(b.level, 1, 200, 1);
    if (b.vipLevel !== undefined) update.vipLevel = safeInt(b.vipLevel, 0, 20, 0);
    if (b.diamonds !== undefined) update.diamonds = safeInt(b.diamonds, 0, 99999999, 0);
    if (b.gold !== undefined) update.gold = safeInt(b.gold, 0, 999999999, 0);
    if (b.stamina !== undefined) update.stamina = safeInt(b.stamina, 0, 99999, 0);
    if (b.maxStamina !== undefined) update.maxStamina = safeInt(b.maxStamina, 1, 9999, 100);
    if (b.arenaCoins !== undefined) update.arenaCoins = safeInt(b.arenaCoins, 0, 99999999, 0);
    if (b.guildCoins !== undefined) update.guildCoins = safeInt(b.guildCoins, 0, 99999999, 0);
    if (b.flashCoins !== undefined) update.flashCoins = safeInt(b.flashCoins, 0, 99999999, 0);
    if (b.combatPower !== undefined) update.combatPower = safeInt(b.combatPower, 0, 999999999, 0);
    if (b.guildName !== undefined) update.guildName = String(b.guildName).trim().slice(0, 40);
    if (b.signaturePokemon !== undefined) update.signaturePokemon = String(b.signaturePokemon).trim().slice(0, 64);
    if (b.isBanned !== undefined) {
      update.isBanned = Boolean(b.isBanned);
      if (update.isBanned) update.authToken = '';
    }

    const doc = await Player.findByIdAndUpdate(req.params.id, { $set: update }, { new: true });
    if (!doc) return res.status(404).json({ ok: false, error: 'Player not found' });
    broadcastWs('player_updated', `Trainer profile synced by Admin (${doc.trainerName})`);
    if (b.combatPower !== undefined || b.level !== undefined || b.isBanned !== undefined || b.trainerName !== undefined) {
      broadcastWs('rankings_updated', '');
    }
    res.json({ ok: true, player: sanitizePlayer(doc) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.delete('/api/players/:id', requireAdminAuth, async (req, res) => {
  try {
    if (!mongoose.Types.ObjectId.isValid(req.params.id)) return res.status(400).json({ ok: false, error: 'Invalid player ID' });
    await Player.findByIdAndDelete(req.params.id);
    broadcastWs('rankings_updated', '');
    res.json({ ok: true });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

// --- Announcements CRUD ---
app.get('/api/announcements', async (req, res) => {
  try {
    if (req.query.all === 'true' && !isAuthorizedAdmin(req)) {
      return res.status(401).json({ ok: false, error: 'Unauthorized admin request' });
    }
    const filter = req.query.all === 'true' ? {} : { active: true };
    const announcements = await Announcement.find(filter).sort({ createdAt: -1 }).lean();
    res.json({ ok: true, announcements: announcements.map(formatAnnouncement) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.post('/api/announcements', requireAdminAuth, async (req, res) => {
  try {
    const b = req.body || {};
    const doc = await Announcement.create({
      title: String(b.title || 'System Notice').trim().slice(0, 120),
      content: String(b.content || '').trim().slice(0, 2000),
      priority: ['Important', 'Event', 'Normal', 'Maintenance'].includes(b.priority) ? b.priority : 'Important',
      active: b.active !== undefined ? Boolean(b.active) : true,
    });
    broadcastWs('announcements_updated', `Notice: ${doc.title}`);
    res.status(201).json({ ok: true, announcement: formatAnnouncement(doc) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.put('/api/announcements/:id', requireAdminAuth, async (req, res) => {
  try {
    if (!mongoose.Types.ObjectId.isValid(req.params.id)) {
      return res.status(400).json({ ok: false, error: 'Invalid announcement ID' });
    }
    const b = req.body || {};
    const update = {};
    if (b.title !== undefined) update.title = String(b.title).trim().slice(0, 120);
    if (b.content !== undefined) update.content = String(b.content).trim().slice(0, 2000);
    if (b.priority !== undefined) update.priority = ['Important', 'Event', 'Normal', 'Maintenance'].includes(b.priority) ? b.priority : 'Important';
    if (b.active !== undefined) update.active = Boolean(b.active);
    const doc = await Announcement.findByIdAndUpdate(req.params.id, { $set: update }, { new: true });
    if (!doc) return res.status(404).json({ ok: false, error: 'Announcement not found' });
    broadcastWs('announcements_updated', '');
    res.json({ ok: true, announcement: formatAnnouncement(doc) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.delete('/api/announcements/:id', requireAdminAuth, async (req, res) => {
  try {
    if (!mongoose.Types.ObjectId.isValid(req.params.id)) return res.status(400).json({ ok: false, error: 'Invalid announcement ID' });
    await Announcement.findByIdAndDelete(req.params.id);
    broadcastWs('announcements_updated', '');
    res.json({ ok: true });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

// --- Server Mails CRUD ---
app.get('/api/mails', async (req, res) => {
  try {
    const acct = String(req.query.accountCode || '').trim();
    const wantsAll = req.query.all === 'true' || !acct;
    if (wantsAll && !isAuthorizedAdmin(req)) {
      return res.status(401).json({ ok: false, error: 'Unauthorized admin request' });
    }
    const filter = wantsAll
      ? {}
      : { $or: [{ targetAccountCode: 'ALL' }, { targetAccountCode: acct }] };
    const docs = await ServerMail.find(filter).sort({ createdAt: -1 }).limit(100).lean();
    res.json({ ok: true, mails: docs.map(formatMail) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.post('/api/mails', requireAdminAuth, async (req, res) => {
  try {
    const b = req.body || {};
    const doc = await ServerMail.create({
      id: await nextNumericId(ServerMail, 1000),
      targetAccountCode: String(b.targetAccountCode || 'ALL').trim().slice(0, 64) || 'ALL',
      title: String(b.title || 'System Reward Mail').trim().slice(0, 120),
      sender: String(b.sender || 'Administrator').trim().slice(0, 64),
      content: String(b.content || '').trim().slice(0, 2000),
      attSummary: String(b.attSummary || '').trim().slice(0, 256),
      rewardDiamonds: safeInt(b.rewardDiamonds, 0, 1000000, 200),
      rewardGold: safeInt(b.rewardGold, 0, 999999999, 25000),
    });
    broadcastWs('mails_updated', `New Mail Arrived: ${doc.title}`);
    res.status(201).json({ ok: true, mail: formatMail(doc) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.delete('/api/mails/:id', requireAdminAuth, async (req, res) => {
  try {
    if (!mongoose.Types.ObjectId.isValid(req.params.id)) return res.status(400).json({ ok: false, error: 'Invalid mail ID' });
    await ServerMail.findByIdAndDelete(req.params.id);
    broadcastWs('mails_updated', '');
    res.json({ ok: true });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

// --- Shop Goods CRUD ---
app.get('/api/shop', async (req, res) => {
  try {
    if (req.query.all === 'true' && !isAuthorizedAdmin(req)) {
      return res.status(401).json({ ok: false, error: 'Unauthorized admin request' });
    }
    const filter = req.query.all === 'true' ? {} : { isActive: true };
    const shopGoods = await ShopGood.find(filter).sort({ createdAt: -1 }).limit(200).lean();
    res.json({ ok: true, shopGoods: shopGoods.map(formatShopGood) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.post('/api/shop', requireAdminAuth, async (req, res) => {
  try {
    const b = req.body || {};
    const coin = safeInt(b.coin, 0, 999999999, 0);
    const rmb = safeInt(b.rmb, 0, 99999999, 0);
    const pvp = safeInt(b.pvp, 0, 99999999, 0);
    const guild = safeInt(b.guild, 0, 99999999, 0);
    if (coin + rmb + pvp + guild <= 0) {
      return res.status(400).json({ ok: false, error: 'At least one positive price is required' });
    }
    const doc = await ShopGood.create({
      id: await nextNumericId(ShopGood, 900000),
      itemId: safeInt(b.itemId, 1, 99999999, 10001),
      name: String(b.name || 'New Shop Item').trim().slice(0, 120),
      coin,
      rmb,
      pvp,
      guild,
      iconKey: String(b.iconKey || '').trim().slice(0, 180),
      isActive: b.isActive !== undefined ? Boolean(b.isActive) : true,
    });
    broadcastWs('shop_updated', '');
    res.status(201).json({ ok: true, shopGood: formatShopGood(doc) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.put('/api/shop/:id', requireAdminAuth, async (req, res) => {
  try {
    if (!mongoose.Types.ObjectId.isValid(req.params.id)) {
      return res.status(400).json({ ok: false, error: 'Invalid shop item ID' });
    }
    const b = req.body || {};
    const update = {};
    if (b.itemId !== undefined) update.itemId = safeInt(b.itemId, 1, 99999999, 10001);
    if (b.name !== undefined) update.name = String(b.name).trim().slice(0, 120);
    if (b.coin !== undefined) update.coin = safeInt(b.coin, 0, 999999999, 0);
    if (b.rmb !== undefined) update.rmb = safeInt(b.rmb, 0, 99999999, 0);
    if (b.pvp !== undefined) update.pvp = safeInt(b.pvp, 0, 99999999, 0);
    if (b.guild !== undefined) update.guild = safeInt(b.guild, 0, 99999999, 0);
    if (b.iconKey !== undefined) update.iconKey = String(b.iconKey).trim().slice(0, 180);
    if (b.isActive !== undefined) update.isActive = Boolean(b.isActive);
    const doc = await ShopGood.findByIdAndUpdate(req.params.id, { $set: update }, { new: true });
    if (!doc) return res.status(404).json({ ok: false, error: 'Shop item not found' });
    broadcastWs('shop_updated', '');
    res.json({ ok: true, shopGood: formatShopGood(doc) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.delete('/api/shop/:id', requireAdminAuth, async (req, res) => {
  try {
    if (!mongoose.Types.ObjectId.isValid(req.params.id)) return res.status(400).json({ ok: false, error: 'Invalid shop item ID' });
    await ShopGood.findByIdAndDelete(req.params.id);
    broadcastWs('shop_updated', '');
    res.json({ ok: true });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

// --- Rankings & Chat ---
app.get('/api/rankings', async (req, res) => {
  try {
    const rankings = await buildRankingsList(50);
    res.json({ ok: true, rankings });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.get('/api/chat', async (req, res) => {
  try {
    const docs = await ChatMessage.find().sort({ createdAt: -1 }).limit(60).lean();
    res.json({ ok: true, chat: docs.map(formatChat) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.delete('/api/chat/:id', requireAdminAuth, async (req, res) => {
  try {
    if (!mongoose.Types.ObjectId.isValid(req.params.id)) return res.status(400).json({ ok: false, error: 'Invalid chat message ID' });
    await ChatMessage.findByIdAndDelete(req.params.id);
    broadcastWs('chat_message', '');
    res.json({ ok: true });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

// --- Authentic Game Reference Catalogs (PokéDex, Bag Items, Stickers) ---
app.get('/api/catalog/pokedex', (req, res) => {
  const q = String(req.query.q || '').trim().toLowerCase();
  const mode = req.query.mode === 'dynamax' ? 'dynamax' : 'monsters';
  const src = mode === 'dynamax' ? pokedexDb.dynamax || [] : pokedexDb.monsters || [];
  const filtered = q
    ? src.filter(
        (m) =>
          String(m.name || '').toLowerCase().includes(q) ||
          String(m.petId || '').includes(q) ||
          String(m.rarity || '').toLowerCase().includes(q)
      )
    : src;
  res.json({ ok: true, total: filtered.length, items: filtered.slice(0, 120) });
});

app.get('/api/catalog/bag', (req, res) => {
  const q = String(req.query.q || '').trim().toLowerCase();
  const tab = String(req.query.tab || '').trim();
  let src = bagDb.items || [];
  if (tab) src = src.filter((x) => x.bagTab === tab);
  if (q) {
    src = src.filter(
      (x) =>
        String(x.name || '').toLowerCase().includes(q) ||
        String(x.uid || '').toLowerCase().includes(q) ||
        String(x.category || '').toLowerCase().includes(q)
    );
  }
  res.json({ ok: true, total: src.length, items: src.slice(0, 120) });
});

// =====================================================================
// Authoritative Auth, Starter, Battle, Shop, Gacha, Quest & Reward APIs
// =====================================================================
const STARTER_CHARACTERS = [
  { key: 'HT_ZJ_ZhuJueNan', name: 'Red', desc: 'Balanced Kanto Trainer' },
  { key: 'HT_ZJ_ZhuJueNv', name: 'Leaf', desc: 'Strategic Kanto Trainer' },
  { key: 'HT_ZJ_ShaoNian', name: 'Brendan', desc: 'Speed-focused Hoenn Ace' },
  { key: 'HT_ZJ_ShaoNv', name: 'May', desc: 'Contest & Coordinator Star' },
  { key: 'HT_ZJ_ZhengTai', name: 'Lucas', desc: 'Rising Sinnoh Prodigy' },
  { key: 'HT_ZJ_LuoLi', name: 'Dawn', desc: 'Energetic Sinnoh Challenger' },
];
const STARTER_PET_IDS = [20451, 20461, 20471, 20412]; // Bulbasaur, Charmander, Squirtle, Pikachu

// Pre-indexed startup caches for O(1) lookups & zero repeated disk/array scans
const monstersById = new Map();
const monstersByRarity = new Map();
const validMonstersPool = [];
for (const m of pokedexDb.monsters || []) {
  if (!m || !m.petId || !m.name) continue;
  const pid = Number(m.petId);
  monstersById.set(pid, m);
  validMonstersPool.push(m);
  const rar = String(m.rarity || 'B').toUpperCase();
  if (!monstersByRarity.has(rar)) monstersByRarity.set(rar, []);
  monstersByRarity.get(rar).push(m);
}

const questsById = new Map();
for (const q of storyQuestsDb.quests || []) {
  if (q && q.id) questsById.set(Number(q.id), q);
}

const cachedWorldMaps = (() => {
  const mapsDir = path.resolve(__dirname, '../../RawAssets/Models_3D/Maps');
  const maps = [];
  if (fs.existsSync(mapsDir)) {
    for (const fn of fs.readdirSync(mapsDir).sort()) {
      if (fn.toLowerCase().endsWith('.glb')) {
        const st = fs.statSync(path.join(mapsDir, fn));
        const id = fn.replace(/\.glb$/i, '');
        maps.push({
          id,
          file: fn,
          sizeMB: Number((st.size / 1048576).toFixed(2)),
          unitySceneReady: id.includes('Trung_Tam_Chu_Thanh') || id.includes('Ngoai_Vi_Vien_Nghien_Cuu'),
        });
      }
    }
  }
  return maps;
})();

function safeInt(value, min, max, fallback = 0) {
  const num = Number(value);
  if (!Number.isFinite(num)) return fallback;
  return Math.max(min, Math.min(max, Math.floor(num)));
}

function hashPassword(password, salt) {
  return new Promise((resolve, reject) => {
    crypto.scrypt(String(password), salt, 64, (err, derivedKey) => {
      if (err) reject(err);
      else resolve(derivedKey.toString('hex'));
    });
  });
}

async function verifyPassword(password, salt, expectedHash) {
  if (!salt || !expectedHash) return false;
  const computed = Buffer.from(await hashPassword(password, salt), 'hex');
  const expected = Buffer.from(expectedHash, 'hex');
  if (computed.length !== expected.length) return false;
  return crypto.timingSafeEqual(computed, expected);
}

function sanitizePlayer(doc) {
  const o = doc.toObject ? doc.toObject() : doc;
  const lv = Number(o.level || 1);
  return {
    _id: String(o._id),
    accountCode: o.accountCode,
    trainerName: o.trainerName,
    level: lv,
    exp: Number(o.exp || 0),
    expMax: Math.max(200, Number(o.expMax || 200 + lv * 80)),
    vipLevel: Number(o.vipLevel || 0),
    diamonds: Number(o.diamonds || 0),
    gold: Number(o.gold || 0),
    stamina: Number(o.stamina || 0),
    maxStamina: Number(o.maxStamina || 100),
    arenaCoins: Number(o.arenaCoins || 0),
    guildCoins: Number(o.guildCoins || 0),
    flashCoins: Number(o.flashCoins || 0),
    combatPower: Number(o.combatPower || 0),
    pokedexCount: Number(o.pokedexCount ?? 0),
    guildName: o.guildName || 'Hector League',
    signaturePokemon: o.signaturePokemon || '',
    isBanned: Boolean(o.isBanned),
    claimedKeys: Array.isArray(o.claimedKeys) ? o.claimedKeys : [],
    starterSelected: Boolean(o.starterSelected),
    selectedCharacterKey: o.selectedCharacterKey || 'HT_ZJ_ZhuJueNan',
    selectedCharacterName: o.selectedCharacterName || 'Red',
    starterPetId: Number(o.starterPetId || 20461),
    ownedPetIds: Array.isArray(o.ownedPetIds) ? o.ownedPetIds : [],
    bagCounts: o.bagCounts || {},
    activeQuests: Array.isArray(o.activeQuests) ? o.activeQuests : [],
    completedQuestIds: Array.isArray(o.completedQuestIds) ? o.completedQuestIds : [],
    battleWins: Number(o.battleWins || 0),
    battleLosses: Number(o.battleLosses || 0),
    totalBattles: Number(o.totalBattles || 0),
    activeMountName: o.activeMountName || '',
    activeCompanionPetId: Number(o.activeCompanionPetId || 0),
    unlockedTitles: Array.isArray(o.unlockedTitles) ? o.unlockedTitles : [],
    equippedTitleId: Number(o.equippedTitleId || 0),
    firstLoginAt: o.firstLoginAt || o.createdAt || null,
  };
}

const MAX_PLAYER_LEVEL = 200;

async function applyAtomicLevelUps(playerId) {
  let leveledUp = false;
  let latest = await Player.findById(playerId).select('level exp expMax stamina maxStamina').lean();
  if (!latest) return { leveledUp: false, doc: null };

  for (let guard = 0; guard < MAX_PLAYER_LEVEL; guard++) {
    const lv = Math.max(1, Number(latest.level || 1));
    if (lv >= MAX_PLAYER_LEVEL) break;
    const expMax = Math.max(200, Number(latest.expMax || 200 + lv * 80));
    if (Number(latest.exp || 0) < expMax) break;
    const nextLv = lv + 1;
    const nextExpMax = 200 + nextLv * 80;
    const curMaxStam = Math.max(100, Number(latest.maxStamina || 100));
    const nextMaxStam = curMaxStam + 2;
    const curStam = Math.max(0, Number(latest.stamina || 0));
    const nextStam = Math.max(curStam, Math.min(nextMaxStam + 500, curStam + 15));
    const updated = await Player.findOneAndUpdate(
      { _id: playerId, level: lv, exp: { $gte: expMax } },
      {
        $inc: { exp: -expMax },
        $set: { level: nextLv, expMax: nextExpMax, maxStamina: nextMaxStam, stamina: nextStam },
      },
      { new: true }
    );
    if (!updated) break;
    leveledUp = true;
    latest = updated;
  }
  const full = await Player.findById(playerId);
  return { leveledUp, doc: full };
}

async function syncAtomicPokedexCount(playerDoc) {
  if (!playerDoc) return playerDoc;
  const ownedLen = Array.isArray(playerDoc.ownedPetIds) ? playerDoc.ownedPetIds.length : 0;
  const curDex = Number(playerDoc.pokedexCount || 0);
  if (ownedLen > curDex) {
    await Player.updateOne({ _id: playerDoc._id }, { $max: { pokedexCount: ownedLen } });
    playerDoc.pokedexCount = ownedLen;
  }
  return playerDoc;
}

async function resolvePlayerFromRequest(req, res = null) {
  const authHeader = String(req.headers.authorization || '');
  let player = null;
  let authedByToken = false;
  if (authHeader.startsWith('Bearer ')) {
    const token = authHeader.slice(7).trim();
    if (token) {
      player = await Player.findOne({ authToken: token });
      if (player) authedByToken = true;
    }
  }
  if (!player) {
    const accountCode = String((req.body && req.body.accountCode) || req.query.accountCode || '').trim();
    if (accountCode) {
      const candidate = await Player.findOne({ accountCode });
      if (candidate) {
        if (candidate.passwordHash && !authedByToken) {
          if (res) res.status(401).json({ ok: false, error: 'Authentication token required' });
          return null;
        }
        player = candidate;
      }
    }
  }
  if (!player) {
    if (res) res.status(404).json({ ok: false, error: 'Player not found' });
    return null;
  }
  if (player.isBanned) {
    if (res) res.status(403).json({ ok: false, error: 'Account is banned' });
    return null;
  }
  return player;
}

function pickMonsterById(petId) {
  return monstersById.get(Number(petId)) || null;
}

function buildEnemyRoster(mode, playerLevel, stageIndex) {
  const lvl = safeInt(playerLevel, 5, 200, 30);
  const stage = safeInt(stageIndex, 1, 999, 1);
  const pool = validMonstersPool.length > 0
    ? validMonstersPool
    : [{ petId: 20461, name: 'Charmander', rarity: 'B', elements: ['EFire'], hp: 65, patk: 70, pdef: 55, spatk: 95, spdef: 60, speed: 80 }];

  let count = 1;
  let powerScale = 0.85;
  let label = `Wild Encounter Lv.${lvl}`;
  let candidates = pool;
  if (mode === 'story') {
    count = Math.min(3, 1 + Math.floor(stage / 5));
    powerScale = 0.9 + stage * 0.03;
    label = `Story Chapter ${stage}`;
  } else if (mode === 'trial' || mode === 'boss') {
    count = 1;
    powerScale = 1.45;
    label = mode === 'boss' ? `Legend Boss #${stage}` : `Trial Stage ${stage}`;
    const highTier = (monstersByRarity.get('SS') || []).concat(monstersByRarity.get('S') || []);
    if (mode === 'boss' && highTier.length > 0) candidates = highTier;
  } else if (mode === 'arena') {
    count = 3;
    powerScale = 1.05;
    label = `Arena Challenger #${stage}`;
  }

  const enemies = [];
  for (let i = 0; i < count; i++) {
    const picked = candidates[crypto.randomInt(candidates.length)];
    const eLvl = Math.max(3, Math.round(lvl * (mode === 'boss' ? 1.1 : 0.92 + i * 0.05)));
    const petIdNum = Number(picked.petId);
    enemies.push({
      petId: petIdNum,
      name: picked.name,
      rarity: picked.rarity || 'B',
      iconKey: petIconById.get(petIdNum) || '',
      level: eLvl,
      elements: Array.isArray(picked.elements) && picked.elements.length ? picked.elements : ['ENormal'],
      hp: Math.round((Number(picked.hp || 70) + eLvl * 14) * powerScale),
      patk: Math.round((Number(picked.patk || 70) + eLvl * 3.2) * powerScale),
      pdef: Math.round((Number(picked.pdef || 65) + eLvl * 2.5) * powerScale),
      spatk: Math.round((Number(picked.spatk || 70) + eLvl * 3.2) * powerScale),
      spdef: Math.round((Number(picked.spdef || 65) + eLvl * 2.5) * powerScale),
      speed: Math.round(Number(picked.speed || 75) + eLvl * 1.4),
    });
  }
  return { label, enemies };
}

// --- Auth: Register / Login / Starter Selection ---
app.post('/api/auth/register', async (req, res) => {
  try {
    const accountCode = String(req.body.accountCode || '').trim();
    const password = String(req.body.password || '');
    const trainerName = String(req.body.trainerName || accountCode).trim().slice(0, 32);

    if (accountCode.length < 3 || accountCode.length > 32) {
      return res.status(400).json({ ok: false, error: 'accountCode must be 3-32 characters' });
    }
    if (password.length < 6) {
      return res.status(400).json({ ok: false, error: 'Password must be at least 6 characters' });
    }

    const exists = await Player.findOne({ accountCode }).lean();
    if (exists) {
      return res.status(409).json({ ok: false, error: 'Account already exists' });
    }

    const salt = crypto.randomBytes(16).toString('hex');
    const hash = await hashPassword(password, salt);
    const token = crypto.randomBytes(32).toString('hex');

    const player = await Player.create({
      accountCode,
      trainerName: trainerName || accountCode,
      passwordSalt: salt,
      passwordHash: hash,
      authToken: token,
      level: 1,
      exp: 0,
      expMax: 280,
      diamonds: 1000,
      gold: 25000,
      stamina: 100,
      maxStamina: 100,
      starterSelected: false,
      ownedPetIds: [],
      pokedexCount: 0,
      firstLoginAt: new Date(),
    });

    res.status(201).json({
      ok: true,
      token,
      player: sanitizePlayer(player),
      starters: { characters: STARTER_CHARACTERS, petIds: STARTER_PET_IDS },
    });
  } catch (err) {
    if (err && err.code === 11000) {
      return res.status(409).json({ ok: false, error: 'Account already exists' });
    }
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.post('/api/auth/login', async (req, res) => {
  try {
    const accountCode = String(req.body.accountCode || '').trim();
    const password = String(req.body.password || '');
    if (!accountCode || !password) {
      return res.status(400).json({ ok: false, error: 'accountCode and password are required' });
    }
    const player = await Player.findOne({ accountCode });
    if (!player) {
      return res.status(401).json({ ok: false, error: 'Invalid credentials' });
    }
    if (player.isBanned) {
      return res.status(403).json({ ok: false, error: 'Account is banned' });
    }
    if (!(await verifyPassword(password, player.passwordSalt, player.passwordHash))) {
      return res.status(401).json({ ok: false, error: 'Invalid credentials' });
    }
    const newToken = crypto.randomBytes(32).toString('hex');
    await Player.updateOne({ _id: player._id }, { $set: { authToken: newToken } });
    player.authToken = newToken;
    res.json({ ok: true, token: newToken, player: sanitizePlayer(player) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.post('/api/auth/starter', async (req, res) => {
  try {
    const player = await resolvePlayerFromRequest(req, res);
    if (!player) return;
    if (player.starterSelected) {
      return res.status(409).json({ ok: false, error: 'Starter has already been selected' });
    }

    const charKey = String(req.body.characterKey || 'HT_ZJ_ZhuJueNan');
    const starterPetId = safeInt(req.body.starterPetId, 1, 9999999, 20461);
    const charMeta = STARTER_CHARACTERS.find((c) => c.key === charKey) || STARTER_CHARACTERS[0];
    const validPetId = STARTER_PET_IDS.includes(starterPetId) ? starterPetId : 20461;
    const petMeta = pickMonsterById(validPetId);

    const updated = await Player.findOneAndUpdate(
      { _id: player._id, starterSelected: { $ne: true } },
      {
        $set: {
          selectedCharacterKey: charMeta.key,
          selectedCharacterName: charMeta.name,
          starterPetId: validPetId,
          starterSelected: true,
          activeCompanionPetId: validPetId,
          ...(petMeta ? { signaturePokemon: petMeta.name } : {}),
        },
        $addToSet: { ownedPetIds: validPetId },
      },
      { new: true }
    );
    if (!updated) {
      return res.status(409).json({ ok: false, error: 'Starter has already been selected' });
    }
    await syncAtomicPokedexCount(updated);

    res.json({ ok: true, player: sanitizePlayer(updated) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

// --- Authoritative Turn-Based Battle Sessions ---
app.post('/api/game/battle/start', async (req, res) => {
  try {
    const player = await resolvePlayerFromRequest(req, res);
    if (!player) return;

    const mode = ['wild', 'story', 'trial', 'arena', 'boss'].includes(req.body.mode) ? req.body.mode : 'wild';
    const stageIndex = safeInt(req.body.stageIndex, 1, 999, 1);
    const { label, enemies } = buildEnemyRoster(mode, player.level, stageIndex);
    const battleId = `BTL_${Date.now()}_${crypto.randomBytes(4).toString('hex')}`;

    await BattleLog.create({
      battleId,
      accountCode: player.accountCode,
      trainerName: player.trainerName,
      mode,
      stageLabel: label,
      enemySummary: enemies.map((e) => `${e.name} Lv.${e.level}`).join(', '),
      enemyPetIds: enemies.map((e) => Number(e.petId)),
      status: 'started',
    });

    res.json({ ok: true, battleId, mode, stageLabel: label, enemies });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.post('/api/game/battle/finish', async (req, res) => {
  let lockedLog = null;
  let playerCommitted = false;
  try {
    const player = await resolvePlayerFromRequest(req, res);
    if (!player) return;

    const battleId = String(req.body.battleId || '').trim();
    if (!battleId) {
      return res.status(400).json({ ok: false, error: 'battleId is required' });
    }
    const result = ['win', 'lose', 'flee'].includes(req.body.result) ? req.body.result : 'lose';
    const turns = safeInt(req.body.turns, 1, 500, 1);
    const rawCapturedPetId = safeInt(req.body.capturedPetId, 0, 9999999, 0);

    // Atomically lock BattleLog FIRST so concurrent duplicate requests can never double-award!
    lockedLog = await BattleLog.findOneAndUpdate(
      { battleId, accountCode: player.accountCode, status: 'started' },
      { $set: { status: 'finalizing' } },
      { new: true }
    );
    if (!lockedLog) {
      const existing = await BattleLog.findOne({ battleId, accountCode: player.accountCode }).select('status').lean();
      if (!existing) return res.status(404).json({ ok: false, error: 'Battle session not found' });
      return res.status(409).json({ ok: false, error: 'Battle already finalized' });
    }

    const mode = lockedLog.mode || 'wild';
    const spawnedIds = Array.isArray(lockedLog.enemyPetIds) ? lockedLog.enemyPetIds.map(Number) : [];
    // Only allow capturing a monster that was ACTUALLY spawned in this wild battle!
    const capturedPetId =
      result === 'win' &&
      mode === 'wild' &&
      rawCapturedPetId > 0 &&
      pickMonsterById(rawCapturedPetId) &&
      (spawnedIds.length === 0 || spawnedIds.includes(rawCapturedPetId))
        ? rawCapturedPetId
        : 0;

    let rewardGold = 0;
    let rewardDiamonds = 0;
    let rewardExp = 0;
    let rewardArenaCoins = 0;

    const incObj = { totalBattles: 1 };
    const updateObj = { $inc: incObj };

    if (result === 'win') {
      incObj.battleWins = 1;
      const mult = mode === 'boss' ? 3 : mode === 'trial' ? 2 : mode === 'arena' ? 1.8 : mode === 'story' ? 1.5 : 1;
      const curLevel = Math.max(1, Number(player.level || 1));
      rewardGold = Math.round((1500 + curLevel * 120) * mult);
      rewardDiamonds = Math.round((mode === 'boss' ? 120 : mode === 'story' ? 40 : mode === 'trial' ? 60 : mode === 'arena' ? 50 : 15));
      rewardExp = Math.round((120 + curLevel * 15) * mult);
      incObj.gold = rewardGold;
      incObj.diamonds = rewardDiamonds;
      incObj.exp = rewardExp;
      if (mode === 'arena') {
        rewardArenaCoins = 60;
        incObj.arenaCoins = rewardArenaCoins;
      }
      if (capturedPetId > 0) {
        updateObj.$addToSet = { ownedPetIds: capturedPetId };
      }
    } else if (result === 'lose') {
      incObj.battleLosses = 1;
      rewardExp = 25;
      incObj.exp = rewardExp;
    }

    const updatedPlayer = await Player.findByIdAndUpdate(player._id, updateObj, { new: true });
    playerCommitted = true;

    if (capturedPetId > 0 && updatedPlayer) {
      await syncAtomicPokedexCount(updatedPlayer);
    }

    if (result === 'win' && Array.isArray(updatedPlayer && updatedPlayer.activeQuests)) {
      for (const q of updatedPlayer.activeQuests) {
        if (!q || q.status !== 'active') continue;
        const qTrigger = String(q.triggerType || 'battle_win');
        const matches =
          qTrigger === 'battle_win' ||
          (qTrigger === 'capture' && capturedPetId > 0) ||
          (qTrigger === mode);
        if (!matches) continue;
        const target = Math.max(1, Number(q.target || 1));
        const nextProg = Math.min(target, Number(q.progress || 0) + 1);
        await Player.updateOne(
          { _id: player._id, 'activeQuests.questId': q.questId, 'activeQuests.status': 'active' },
          {
            $set: {
              'activeQuests.$.progress': nextProg,
              'activeQuests.$.status': nextProg >= target ? 'ready' : 'active',
            },
          }
        );
      }
    }

    const { leveledUp, doc: finalPlayer } = rewardExp > 0
      ? await applyAtomicLevelUps(player._id)
      : { leveledUp: false, doc: await Player.findById(player._id) };

    await BattleLog.updateOne(
      { _id: lockedLog._id },
      {
        $set: {
          status: result,
          turns,
          capturedPetId,
          rewardGold,
          rewardDiamonds,
          rewardExp,
          finishedAt: new Date(),
        },
      }
    );

    res.json({
      ok: true,
      result,
      leveledUp,
      rewards: { gold: rewardGold, diamonds: rewardDiamonds, exp: rewardExp, capturedPetId, arenaCoins: rewardArenaCoins },
      player: sanitizePlayer(finalPlayer || updatedPlayer || player),
    });
  } catch (err) {
    if (lockedLog && !playerCommitted) {
      try {
        await BattleLog.updateOne({ _id: lockedLog._id, status: 'finalizing' }, { $set: { status: 'started' } });
      } catch {}
    }
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.get('/api/game/battle-logs', requireAdminAuth, async (req, res) => {
  try {
    const limit = safeInt(req.query.limit, 1, 100, 50);
    const logs = await BattleLog.find().sort({ createdAt: -1 }).limit(limit).lean();
    res.json({ ok: true, logs });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

// --- Authoritative Shop Purchase ---
app.post('/api/game/shop/buy', async (req, res) => {
  try {
    const player = await resolvePlayerFromRequest(req, res);
    if (!player) return;

    const shopItemId = String(req.body.shopItemId || '').trim();
    const quantity = safeInt(req.body.quantity, 1, 99, 1);
    let query = null;
    if (mongoose.Types.ObjectId.isValid(shopItemId)) {
      query = { _id: shopItemId };
    } else if (/^\d+$/.test(shopItemId)) {
      query = { id: Number(shopItemId) };
    } else {
      return res.status(400).json({ ok: false, error: 'Invalid shopItemId' });
    }

    const good = await ShopGood.findOne(query).lean();
    if (!good || !good.isActive) {
      return res.status(404).json({ ok: false, error: 'Shop item not found' });
    }

    let currencyField = null;
    let cost = 0;
    let errMsg = 'Insufficient currency';
    if (good.rmb > 0) {
      currencyField = 'diamonds'; cost = good.rmb * quantity; errMsg = 'Insufficient diamonds';
    } else if (good.coin > 0) {
      currencyField = 'gold'; cost = good.coin * quantity; errMsg = 'Insufficient gold';
    } else if (good.pvp > 0) {
      currencyField = 'arenaCoins'; cost = good.pvp * quantity; errMsg = 'Insufficient arena coins';
    } else if (good.guild > 0) {
      currencyField = 'guildCoins'; cost = good.guild * quantity; errMsg = 'Insufficient guild coins';
    } else {
      return res.status(400).json({ ok: false, error: 'Shop item has no valid price' });
    }

    const hasBagMatch = good.itemId > 0 && (Boolean(resolveBagUid(good.itemId)) || bagUidById.has(Number(good.itemId)));
    const isPet = good.itemId > 0 && !hasBagMatch && Boolean(pickMonsterById(good.itemId));
    const bagKey = resolveBagUid(good.itemId) || sanitizeBagKey(good.itemId) || sanitizeBagKey(good.id) || sanitizeBagKey(good.name) || 'item_unknown';

    const atomicUpdate = { $inc: { [currencyField]: -cost } };
    if (isPet) {
      atomicUpdate.$addToSet = { ownedPetIds: Number(good.itemId) };
    } else {
      atomicUpdate.$inc[`bagCounts.${bagKey}`] = quantity;
    }

    const updated = await Player.findOneAndUpdate(
      { _id: player._id, [currencyField]: { $gte: cost } },
      atomicUpdate,
      { new: true }
    );
    if (!updated) {
      return res.status(400).json({ ok: false, error: errMsg });
    }
    if (isPet) {
      await syncAtomicPokedexCount(updated);
    }

    res.json({ ok: true, purchased: { name: good.name, quantity, itemKey: bagKey, isPet }, player: sanitizePlayer(updated) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

// --- Authoritative Gacha / Capsule Draw ---
const GACHA_COSTS = (() => {
  const lt = Array.isArray(menuDb.lotteryTypes) ? menuDb.lotteryTypes : [];
  const findCost = (id, field, fb) => {
    const row = lt.find((x) => Number(x.id) === id);
    return row && Number(row[field]) > 0 ? Number(row[field]) : fb;
  };
  return {
    normal: { 1: findCost(1001, 'coin', 10000), 10: findCost(1002, 'coin', 90000) },
    advanced: { 1: findCost(1003, 'diamond', 280), 10: findCost(1004, 'diamond', 2488) },
  };
})();

app.post('/api/game/gacha/draw', async (req, res) => {
  try {
    const player = await resolvePlayerFromRequest(req, res);
    if (!player) return;

    const tier = req.body.tier === 'normal' ? 'normal' : 'advanced';
    const rawCount = Number(req.body.count);
    if (rawCount !== 1 && rawCount !== 10) {
      return res.status(400).json({ ok: false, error: 'count must be 1 or 10' });
    }
    const count = rawCount;
    const costDiamonds = tier === 'advanced' ? GACHA_COSTS.advanced[count] : 0;
    const costGold = tier === 'normal' ? GACHA_COSTS.normal[count] : 0;

    const currencyField = costDiamonds > 0 ? 'diamonds' : 'gold';
    const cost = costDiamonds > 0 ? costDiamonds : costGold;

    const existingOwned = new Set((player.ownedPetIds || []).map(Number));
    const pulls = [];
    const newPetIds = [];

    for (let i = 0; i < count; i++) {
      const r = crypto.randomInt(10000) / 10000;
      let desired = 'B';
      if (tier === 'advanced') {
        desired = r < 0.04 ? 'SS' : r < 0.2 ? 'S' : r < 0.55 ? 'A' : 'B';
      } else {
        desired = r < 0.08 ? 'A' : r < 0.45 ? 'B' : 'C';
      }
      const candidates = monstersByRarity.get(desired);
      const src = candidates && candidates.length > 0 ? candidates : validMonstersPool;
      if (src.length === 0) break;
      const picked = src[crypto.randomInt(src.length)];
      const pid = Number(picked.petId);
      const isNew = !existingOwned.has(pid);
      if (isNew) {
        existingOwned.add(pid);
        newPetIds.push(pid);
      }
      pulls.push({ petId: pid, name: picked.name, rarity: picked.rarity || desired, isNew });
    }

    const update = { $inc: { [currencyField]: -cost } };
    if (newPetIds.length > 0) {
      update.$addToSet = { ownedPetIds: { $each: newPetIds } };
    }

    const updated = await Player.findOneAndUpdate(
      { _id: player._id, [currencyField]: { $gte: cost } },
      update,
      { new: true }
    );
    if (!updated) {
      return res.status(400).json({ ok: false, error: costDiamonds > 0 ? 'Insufficient diamonds' : 'Insufficient gold' });
    }
    await syncAtomicPokedexCount(updated);

    res.json({ ok: true, tier, count, costDiamonds, costGold, pulls, player: sanitizePlayer(updated) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

// --- Authoritative Stamina Purchase ---
app.post('/api/game/stamina/buy', async (req, res) => {
  try {
    const player = await resolvePlayerFromRequest(req, res);
    if (!player) return;

    const costDiamonds = 50;
    const gainStamina = 60;
    const maxCap = Math.max(100, Number(player.maxStamina || 100)) + 500;
    if (Number(player.stamina || 0) >= maxCap) {
      return res.status(400).json({ ok: false, error: 'Stamina is already at maximum cap' });
    }

    const updated = await Player.findOneAndUpdate(
      { _id: player._id, diamonds: { $gte: costDiamonds }, stamina: { $lt: maxCap } },
      {
        $inc: { diamonds: -costDiamonds },
        $set: { stamina: Math.min(maxCap, Number(player.stamina || 0) + gainStamina) },
      },
      { new: true }
    );
    if (!updated) {
      return res.status(400).json({ ok: false, error: 'Insufficient diamonds or stamina at cap' });
    }
    res.json({ ok: true, costDiamonds, gainStamina, player: sanitizePlayer(updated) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

// --- Authoritative Quest State Machine ---
app.post('/api/game/quest/accept', async (req, res) => {
  try {
    const player = await resolvePlayerFromRequest(req, res);
    if (!player) return;

    const questId = safeInt(req.body.questId, 1, 9999999, 0);
    if (!questId) return res.status(400).json({ ok: false, error: 'questId is required' });
    const qMeta = questsById.get(questId);
    if (!qMeta) return res.status(404).json({ ok: false, error: 'Quest not found' });

    if ((player.completedQuestIds || []).includes(questId)) {
      return res.status(409).json({ ok: false, error: 'Quest already completed' });
    }
    const goalText = `${qMeta.goalDesc || ''} ${qMeta.questDesc || ''}`.toLowerCase();
    const triggerType = goalText.includes('catch') || goalText.includes('capture')
      ? 'capture'
      : 'battle_win';

    const updated = await Player.findOneAndUpdate(
      {
        _id: player._id,
        completedQuestIds: { $ne: questId },
        'activeQuests.questId': { $ne: questId },
      },
      {
        $push: {
          activeQuests: {
            questId,
            questName: qMeta.questName || `Quest #${questId}`,
            status: 'active',
            triggerType,
            progress: 0,
            target: 1,
          },
        },
      },
      { new: true }
    );
    const resultDoc = updated || await Player.findById(player._id);
    res.json({ ok: true, player: sanitizePlayer(resultDoc || player) });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

app.post('/api/game/quest/complete', async (req, res) => {
  try {
    const player = await resolvePlayerFromRequest(req, res);
    if (!player) return;

    const questId = safeInt(req.body.questId, 1, 9999999, 0);
    if (!questId) return res.status(400).json({ ok: false, error: 'questId is required' });
    if ((player.completedQuestIds || []).includes(questId)) {
      return res.status(409).json({ ok: false, error: 'Quest reward already claimed' });
    }
    const qMeta = questsById.get(questId);
    if (!qMeta) return res.status(404).json({ ok: false, error: 'Quest not found' });

    const activeEntry = (player.activeQuests || []).find((q) => Number(q && q.questId) === questId);
    if (!activeEntry || (activeEntry.status !== 'ready' && Number(activeEntry.progress || 0) < Number(activeEntry.target || 1))) {
      return res.status(400).json({ ok: false, error: 'Quest objectives are not yet complete' });
    }

    const rewardGold = safeInt(qMeta.gold, 0, 10000000, 0);
    const rewardDiamonds = safeInt(qMeta.rmb, 0, 50000, 0);
    const rewardExp = safeInt(qMeta.exp, 0, 1000000, 0);

    // Atomic completion guard re-verifies quest is in activeQuests & ready to prevent concurrent double-claims
    const claimedDoc = await Player.findOneAndUpdate(
      {
        _id: player._id,
        completedQuestIds: { $ne: questId },
        activeQuests: {
          $elemMatch: {
            questId,
            $or: [{ status: 'ready' }, { progress: { $gte: Math.max(1, Number(activeEntry.target || 1)) } }],
          },
        },
      },
      {
        $inc: { gold: rewardGold, diamonds: rewardDiamonds, exp: rewardExp },
        $addToSet: { completedQuestIds: questId, claimedKeys: `quest_${questId}` },
        $pull: { activeQuests: { questId } },
      },
      { new: true }
    );
    if (!claimedDoc) {
      return res.status(409).json({ ok: false, error: 'Quest reward already claimed or objectives not ready' });
    }
    const { leveledUp, doc: finalDoc } = rewardExp > 0
      ? await applyAtomicLevelUps(player._id)
      : { leveledUp: false, doc: claimedDoc };

    res.json({
      ok: true,
      leveledUp,
      rewards: { gold: rewardGold, diamonds: rewardDiamonds, exp: rewardExp },
      player: sanitizePlayer(finalDoc || claimedDoc),
    });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

// --- Authoritative Atomic Reward Claim (Server-Verified Rewards) ---
app.post('/api/game/claim-reward', async (req, res) => {
  try {
    const player = await resolvePlayerFromRequest(req, res);
    if (!player) return;

    const rawClaimKey = String(req.body.claimKey || '').trim().slice(0, 128);
    if (!rawClaimKey) return res.status(400).json({ ok: false, error: 'claimKey is required' });

    const existingClaimed = new Set(Array.isArray(player.claimedKeys) ? player.claimedKeys : []);
    if (existingClaimed.has(rawClaimKey)) {
      return res.status(409).json({ ok: false, error: 'Reward already claimed' });
    }

    let canonicalKey = rawClaimKey;
    let aliasKeys = [rawClaimKey];
    let rewardGold = 0;
    let rewardDiamonds = 0;
    let rewardFlashCoins = 0;
    let rewardStamina = 0;
    const addPetIds = [];
    const addTitleIds = [];
    const bagIncrements = {};
    let verified = false;

    if (rawClaimKey.startsWith('Event_') || rawClaimKey.startsWith('event_') || rawClaimKey.startsWith('SrvEv_')) {
      const idPart = rawClaimKey.slice(6);
      const ev = mongoose.Types.ObjectId.isValid(idPart)
        ? await GameEvent.findById(idPart).lean()
        : await GameEvent.findOne({ id: safeInt(idPart, 1, 99999999, -1) }).lean();
      if (ev && ev.isActive) {
        canonicalKey = `SrvEv_${String(ev._id)}`;
        aliasKeys = [
          rawClaimKey,
          canonicalKey,
          `Event_${String(ev._id)}`,
          `event_${String(ev._id)}`,
          `SrvEv_${ev.id}`,
          `Event_${ev.id}`,
          `event_${ev.id}`,
        ];
        if (aliasKeys.some((k) => existingClaimed.has(k))) {
          return res.status(409).json({ ok: false, error: 'Reward already claimed' });
        }
        rewardGold = safeInt(ev.rewardGold, 0, 10000000, 0);
        rewardDiamonds = safeInt(ev.rewardDiamonds, 0, 50000, 0);
        rewardStamina = safeInt(ev.rewardStamina, 0, 999, 0);
        if (ev.rewardItemName && safeInt(ev.rewardItemCount, 0, 9999, 0) > 0) {
          const k = resolveBagUid(ev.rewardItemName) || sanitizeBagKey(ev.rewardItemName);
          if (k) {
            bagIncrements[`bagCounts.${k}`] = (bagIncrements[`bagCounts.${k}`] || 0) + safeInt(ev.rewardItemCount, 1, 9999, 1);
          }
        }
        verified = true;
      }
    } else if (rawClaimKey.startsWith('Mail_') || rawClaimKey.startsWith('mail_') || rawClaimKey.startsWith('SrvMail_')) {
      const idPart = rawClaimKey.startsWith('SrvMail_') ? rawClaimKey.slice(8) : rawClaimKey.slice(5);
      const mail = mongoose.Types.ObjectId.isValid(idPart)
        ? await ServerMail.findById(idPart).lean()
        : await ServerMail.findOne({ id: safeInt(idPart, 1, 99999999, -1) }).lean();
      if (mail && (mail.targetAccountCode === 'ALL' || mail.targetAccountCode === player.accountCode)) {
        canonicalKey = `SrvMail_${String(mail._id)}`;
        aliasKeys = [
          rawClaimKey,
          canonicalKey,
          `Mail_${String(mail._id)}`,
          `mail_${String(mail._id)}`,
          `SrvMail_${mail.id}`,
          `Mail_${mail.id}`,
          `mail_${mail.id}`,
        ];
        if (aliasKeys.some((k) => existingClaimed.has(k))) {
          return res.status(409).json({ ok: false, error: 'Reward already claimed' });
        }
        rewardGold = safeInt(mail.rewardGold, 0, 10000000, 0);
        rewardDiamonds = safeInt(mail.rewardDiamonds, 0, 50000, 0);
        verified = true;
      }
    } else if (/^SDG_Day_([1-7])$/.test(rawClaimKey)) {
      const dayNum = Number(rawClaimKey.split('_')[2]);
      const firstLoginMs = new Date(player.firstLoginAt || player.createdAt || Date.now()).getTime();
      const elapsedDays = Math.max(1, Math.floor((Date.now() - firstLoginMs) / 86400000) + 1);
      if (dayNum > elapsedDays) {
        return res.status(400).json({ ok: false, error: `Day ${dayNum} reward unlocks on login day ${dayNum}` });
      }
      const dayDoc = await SevenDayGift.findOne({ day: dayNum }).lean();
      if (dayDoc && Array.isArray(dayDoc.rewards)) {
        for (const rw of dayDoc.rewards) {
          if (rw.rewardType === 2) {
            if (rw.rewardId === 1) rewardDiamonds += safeInt(rw.num, 0, 50000, 0);
            else if (rw.rewardId === 2) rewardFlashCoins += safeInt(rw.num, 0, 100000, 0);
            else if (rw.rewardId === 6) rewardStamina += safeInt(rw.num, 0, 999, 0);
          } else if (rw.rewardType === 1 && rw.rewardId > 0) {
            const petId = rw.rewardId === 20001 ? 20412 : rw.rewardId === 20003 ? 20421 : Number(rw.rewardId);
            if (pickMonsterById(petId)) addPetIds.push(petId);
          } else if (rw.rewardType === 4 && rw.rewardId > 0) {
            if (validTitleIdSet.size === 0 || validTitleIdSet.has(Number(rw.rewardId))) {
              addTitleIds.push(Number(rw.rewardId));
            }
          } else if (rw.rewardId > 0) {
            const k = resolveBagUid(rw.rewardId) || sanitizeBagKey(rw.rewardId);
            if (k) bagIncrements[`bagCounts.${k}`] = (bagIncrements[`bagCounts.${k}`] || 0) + safeInt(rw.num, 1, 9999, 1);
          }
        }
        verified = true;
      }
    } else if (/^OA_(\d+)_(\d+)$/.test(rawClaimKey)) {
      const m = rawClaimKey.match(/^OA_(\d+)_(\d+)$/);
      const actDoc = await ActivityCategory.findOne({ id: Number(m[1]), isActive: true }).lean();
      const task = actDoc && Array.isArray(actDoc.tasks) ? actDoc.tasks.find((t) => Number(t.taskId) === Number(m[2])) : null;
      if (actDoc && task) {
        if (actDoc.type === 'ELevels') {
          if (player.level < Number(task.target || 1)) {
            return res.status(400).json({ ok: false, error: 'Level requirement not met' });
          }
        } else if (actDoc.type === 'EVipmianfei' || actDoc.type === 'EVIPPackage') {
          if (player.vipLevel < Number(task.cond1 || 0)) {
            return res.status(400).json({ ok: false, error: 'VIP requirement not met' });
          }
        } else if (actDoc.type === 'Eshouji') {
          const reqPet = Number(task.cond1 || 0);
          if (reqPet > 0 && !(player.ownedPetIds || []).map(Number).includes(reqPet)) {
            return res.status(400).json({ ok: false, error: 'Required Pokémon not yet collected' });
          }
        } else if (actDoc.type === 'Epikaqiu') {
          // Daily VIT feast claimable once per task key
        } else {
          return res.status(400).json({ ok: false, error: `Activity type '${actDoc.type}' requires server-verified completion` });
        }

        for (const rw of task.rewards || []) {
          if (rw.rewardType === 2) {
            if (rw.rewardId === 1) rewardDiamonds += safeInt(rw.num, 0, 50000, 0);
            else if (rw.rewardId === 2) {
              if (String(rw.name || '').toLowerCase().includes('flash')) {
                rewardFlashCoins += safeInt(rw.num, 0, 100000, 0);
              } else {
                rewardGold += safeInt(rw.num, 0, 10000000, 0);
              }
            } else if (rw.rewardId === 6) rewardStamina += safeInt(rw.num, 0, 999, 0);
          } else if (rw.rewardType === 1 && rw.rewardId > 0) {
            if (pickMonsterById(Number(rw.rewardId))) addPetIds.push(Number(rw.rewardId));
          } else if (rw.rewardType === 4 && rw.rewardId > 0) {
            if (validTitleIdSet.size === 0 || validTitleIdSet.has(Number(rw.rewardId))) {
              addTitleIds.push(Number(rw.rewardId));
            }
          } else if (rw.rewardType === 0 && rw.rewardId > 0) {
            const k = resolveBagUid(rw.rewardId) || sanitizeBagKey(rw.rewardId);
            if (k) bagIncrements[`bagCounts.${k}`] = (bagIncrements[`bagCounts.${k}`] || 0) + safeInt(rw.num, 1, 9999, 1);
          }
        }
        verified = true;
      }
    }

    if (!verified) {
      return res.status(400).json({ ok: false, error: 'Unrecognized or expired reward claimKey' });
    }

    const maxStamCap = Math.max(100, Number(player.maxStamina || 100)) + 500;
    const clampedStamInc = rewardStamina > 0 ? Math.max(0, Math.min(rewardStamina, maxStamCap - Number(player.stamina || 0))) : 0;

    const incObj = {
      gold: rewardGold,
      diamonds: rewardDiamonds,
      flashCoins: rewardFlashCoins,
      stamina: clampedStamInc,
      ...bagIncrements,
    };
    const update = {
      $addToSet: { claimedKeys: canonicalKey },
      $inc: incObj,
    };
    if (addPetIds.length > 0) {
      update.$addToSet.ownedPetIds = { $each: addPetIds };
    }
    if (addTitleIds.length > 0) {
      update.$addToSet.unlockedTitles = { $each: addTitleIds };
    }

    const updated = await Player.findOneAndUpdate(
      { _id: player._id, claimedKeys: { $nin: Array.from(new Set(aliasKeys)) } },
      update,
      { new: true }
    );
    if (!updated) {
      return res.status(409).json({ ok: false, error: 'Reward already claimed' });
    }
    if (addPetIds.length > 0) {
      await syncAtomicPokedexCount(updated);
    }

    res.json({
      ok: true,
      claimKey: canonicalKey,
      rewards: {
        gold: rewardGold,
        diamonds: rewardDiamonds,
        flashCoins: rewardFlashCoins,
        stamina: clampedStamInc,
        addedPetIds: addPetIds,
        addedTitleIds: addTitleIds,
      },
      player: sanitizePlayer(updated),
    });
  } catch (err) {
    res.status(500).json({ ok: false, error: err.message });
  }
});

// --- World Map Registry (cached at startup — zero per-request disk I/O) ---
app.get('/api/game/maps', (req, res) => {
  res.json({ ok: true, total: cachedWorldMaps.length, maps: cachedWorldMaps });
});

// Serve compiled React Web Admin at / so http://localhost:5000 also hosts Web Admin directly
const ADMIN_DIST_DIR = path.resolve(__dirname, '../../admin/dist');
if (fs.existsSync(ADMIN_DIST_DIR)) {
  app.use(express.static(ADMIN_DIST_DIR));
  app.get(/^\/(?!api|ws).*/, (req, res) => {
    res.sendFile(path.join(ADMIN_DIST_DIR, 'index.html'));
  });
}

let localMongod = null;
let shuttingDown = false;
async function gracefulShutdown(signal) {
  if (shuttingDown) return;
  shuttingDown = true;
  console.log(`[Shutdown] Received ${signal}, closing cleanly...`);
  try { clearInterval(wsHeartbeatInterval); } catch {}
  try {
    for (const c of wss.clients) {
      try { c.close(1001, 'Server shutting down'); } catch {}
    }
    wss.close();
  } catch {}
  try { server.close(); } catch {}
  try { await mongoose.disconnect(); } catch {}
  if (localMongod) {
    try { await localMongod.stop(); } catch {}
  }
  process.exit(0);
}
process.on('SIGINT', () => gracefulShutdown('SIGINT'));
process.on('SIGTERM', () => gracefulShutdown('SIGTERM'));

// Connect to MongoDB (Primary: .env MONGODB_URI Atlas; Fallback: Persistent Local mongod)
async function startServer() {
  let connectedAtlas = false;
  if (MONGODB_URI) {
    try {
      console.log('[MongoDB] Connecting to MONGODB_URI from server/.env...');
      await mongoose.connect(MONGODB_URI, { serverSelectionTimeoutMS: 6500 });
      activeMongoMode = 'MongoDB Atlas Cloud';
      connectedAtlas = true;
      console.log(`[MongoDB] Connected directly to MongoDB Atlas ("${mongoose.connection.name}")!`);
    } catch (atlasErr) {
      console.warn(`[MongoDB] Atlas connection blocked (${atlasErr.message.split('\n')[0]}).`);
    }
  } else {
    console.log('[MongoDB] MONGODB_URI is empty -> using local persistent MongoDB (WiredTiger)...');
  }

  if (!connectedAtlas) {
    console.log('[MongoDB] Starting real persistent local MongoDB (WiredTiger)...');
    const { MongoMemoryServer } = require('mongodb-memory-server');
    const localDbDir = path.resolve(__dirname, '../mongodb_data');
    fs.mkdirSync(localDbDir, { recursive: true });
    localMongod = await MongoMemoryServer.create({
      instance: {
        dbName: 'pokemon',
        dbPath: localDbDir,
        storageEngine: 'wiredTiger',
      },
    });
    const localUri = localMongod.getUri('pokemon');
    await mongoose.connect(localUri);
    activeMongoMode = 'Local MongoDB (mongod WiredTiger)';
    console.log(`[MongoDB] Connected to persistent local MongoDB at ${localUri}`);
  }

  await seedInitialDatabaseIfEmpty();
  server.listen(PORT, () => {
    console.log(`[GameServer] Listening on http://localhost:${PORT} (WebSocket: ws://localhost:${PORT}/ws)`);
  });
}

startServer().catch((err) => {
  console.error('[FATAL] Failed starting server:', err);
  process.exit(1);
});
