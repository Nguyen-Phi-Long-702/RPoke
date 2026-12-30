const { spawn } = require('child_process');
const path = require('path');

const SERVER_ENTRY = path.resolve(__dirname, '../src/index.js');
const PORT = Number(process.env.TEST_PORT || 5099);
const BASE = `http://127.0.0.1:${PORT}/api`;
const ADMIN_KEY = process.env.ADMIN_API_KEY || 'ci_smoke_admin_key_2026';
const USE_MEMORY = process.argv.includes('--memory') || !process.env.MONGODB_URI;

function assert(cond, msg) {
  if (!cond) throw new Error(`ASSERT FAIL: ${msg}`);
}

async function req(route, { method = 'GET', body, token, admin } = {}) {
  const headers = { 'Content-Type': 'application/json' };
  if (token) headers.Authorization = `Bearer ${token}`;
  if (admin) headers['x-admin-key'] = ADMIN_KEY;
  const res = await fetch(`${BASE}${route}`, {
    method,
    headers,
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
  const data = await res.json().catch(() => ({}));
  return { status: res.status, data };
}

(async () => {
  let mongod = null;
  let mongoUri = process.env.MONGODB_URI || '';

  if (USE_MEMORY) {
    const { MongoMemoryServer } = require('mongodb-memory-server');
    mongod = await MongoMemoryServer.create({ instance: { dbName: 'pokemon_ci_smoke' } });
    mongoUri = mongod.getUri('pokemon_ci_smoke');
    console.log('[SmokeTest] Using isolated mongodb-memory-server');
  } else {
    console.log('[SmokeTest] Using MONGODB_URI from environment');
  }

  const child = spawn(process.execPath, [SERVER_ENTRY], {
    env: {
      ...process.env,
      PORT: String(PORT),
      MONGODB_URI: mongoUri,
      ADMIN_API_KEY: ADMIN_KEY,
    },
    stdio: ['ignore', 'pipe', 'pipe'],
  });

  let logs = '';
  child.stdout.on('data', (d) => { logs += d.toString(); });
  child.stderr.on('data', (d) => { logs += d.toString(); });

  try {
    let ready = false;
    for (let i = 0; i < 60; i++) {
      await new Promise((r) => setTimeout(r, 250));
      try {
        const h = await req('/health');
        if (h.status === 200 && h.data.mongoConnected) {
          ready = true;
          break;
        }
      } catch {
        // still booting
      }
    }
    assert(ready, `Server failed to become ready.\nLogs:\n${logs}`);
    console.log('PASS: Server started & connected to MongoDB');

    // 1. Admin endpoint protection
    assert((await req('/players')).status === 401, '/players must require admin key');
    assert((await req('/players', { admin: true })).status === 200, '/players accepts admin key');
    assert((await req('/stats/dashboard')).status === 401, '/stats/dashboard must require admin key');
    assert((await req('/game/battle-logs')).status === 401, '/game/battle-logs must require admin key');
    assert((await req('/events?all=true')).status === 401, '/events?all=true must require admin key');
    assert((await req('/events')).status === 200, '/events public active list allowed');
    console.log('PASS: Admin endpoint protection verified');

    // 2. Register & protected bootstrap
    const acct = `CI_${Date.now()}`;
    const reg = await req('/auth/register', {
      method: 'POST',
      body: { accountCode: acct, password: 'password123', trainerName: 'CIHero' },
    });
    assert(reg.status === 201 && reg.data.token && reg.data.player.pokedexCount === 0, 'Register failed');
    const token = reg.data.token;

    assert((await req('/client/bootstrap', { method: 'POST', body: { accountCode: acct } })).status === 401,
      'Bootstrap must require Bearer token for password accounts');
    assert((await req('/client/bootstrap', { method: 'POST', body: { accountCode: acct }, token })).status === 200,
      'Bootstrap with valid Bearer token must succeed');
    console.log('PASS: Auth & protected bootstrap verified');

    // 3. Starter selection atomicity
    const st1 = await req('/auth/starter', {
      method: 'POST',
      body: { accountCode: acct, characterKey: 'HT_ZJ_ZhuJueNan', starterPetId: 20461 },
      token,
    });
    assert(st1.status === 200 && st1.data.player.starterSelected && st1.data.player.pokedexCount === 1, 'Starter select failed');
    assert((await req('/auth/starter', {
      method: 'POST',
      body: { accountCode: acct, characterKey: 'HT_ZJ_ZhuJueNan', starterPetId: 20451 },
      token,
    })).status === 409, 'Double starter select must return 409');
    console.log('PASS: Starter selection atomicity verified');

    // 4. Canonical event claim-key dedup
    const evList = await req('/events');
    const ev = evList.data.events[0];
    assert(ev && ev._id, 'Seeded event missing');
    const ev1 = await req('/game/claim-reward', { method: 'POST', body: { claimKey: `Event_${ev._id}` }, token });
    assert(ev1.status === 200 && ev1.data.claimKey === `SrvEv_${ev._id}`, 'Event claim1 failed');
    assert((await req('/game/claim-reward', { method: 'POST', body: { claimKey: `SrvEv_${ev._id}` }, token })).status === 409,
      'Canonical SrvEv_ alias must 409');
    assert((await req('/game/claim-reward', { method: 'POST', body: { claimKey: `event_${ev._id}` }, token })).status === 409,
      'Canonical event_ alias must 409');
    console.log('PASS: Canonical Event_ / SrvEv_ / event_ dedup verified');

    // 5. Canonical mail claim-key dedup
    const mails = await req(`/mails?accountCode=${encodeURIComponent(acct)}`);
    const mail = mails.data.mails[0];
    assert(mail && mail._id, 'Seeded mail missing');
    const m1 = await req('/game/claim-reward', { method: 'POST', body: { claimKey: `Mail_${mail._id}` }, token });
    assert(m1.status === 200 && m1.data.claimKey === `SrvMail_${mail._id}`, 'Mail claim1 failed');
    assert((await req('/game/claim-reward', { method: 'POST', body: { claimKey: `SrvMail_${mail._id}` }, token })).status === 409,
      'Canonical SrvMail_ alias must 409');
    console.log('PASS: Canonical Mail_ / SrvMail_ dedup verified');

    // 6. 7-Day Gift Day 1 & Day 4 lock
    const sdg1 = await req('/game/claim-reward', { method: 'POST', body: { claimKey: 'SDG_Day_1' }, token });
    assert(sdg1.status === 200 && sdg1.data.player.ownedPetIds.includes(20412), 'SDG Day 1 should grant Pikachu 20412');
    assert((await req('/game/claim-reward', { method: 'POST', body: { claimKey: 'SDG_Day_4' }, token })).status === 400,
      'SDG Day 4 must be locked on login Day 1');
    console.log('PASS: 7-Day Gift login-day lock verified');

    // 7. Unverified activity rejection
    assert((await req('/game/claim-reward', { method: 'POST', body: { claimKey: 'OA_207_5238' }, token })).status === 400,
      'Unverified ECharge activity must be rejected');
    console.log('PASS: Activity ECharge rejection verified');

    // 8. Shop itemId/petId collision fix (20701)
    const createdGood = await req('/shop', {
      method: 'POST',
      admin: true,
      body: { itemId: 20701, name: "Wish Star 'Insect'", coin: 100, rmb: 0, pvp: 0, guild: 0 },
    });
    assert(createdGood.status === 201, 'Create colliding shop item failed');
    const buy = await req('/game/shop/buy', {
      method: 'POST',
      body: { shopItemId: createdGood.data.shopGood._id, quantity: 1 },
      token,
    });
    assert(buy.status === 200 && buy.data.purchased.isPet === false, 'itemId 20701 must be bag item, not pet');
    console.log('PASS: Shop itemId/petId collision fix verified');

    // 9. Stamina purchase
    const preSta = buy.data.player.stamina;
    const preDia = buy.data.player.diamonds;
    const staRes = await req('/game/stamina/buy', { method: 'POST', body: { accountCode: acct }, token });
    assert(staRes.status === 200 && staRes.data.player.diamonds === preDia - 50 && staRes.data.player.stamina === preSta + 60,
      'Stamina purchase math mismatch');
    console.log('PASS: Stamina purchase verified');

    // 10. Atomic battle/finish concurrency race test
    const bStart = await req('/game/battle/start', { method: 'POST', body: { mode: 'wild', stageIndex: 1 }, token });
    assert(bStart.status === 200 && bStart.data.battleId, 'Battle start failed');
    const [f1, f2] = await Promise.all([
      req('/game/battle/finish', {
        method: 'POST',
        body: { battleId: bStart.data.battleId, result: 'win', turns: 4, capturedPetId: bStart.data.enemies[0].petId },
        token,
      }),
      req('/game/battle/finish', {
        method: 'POST',
        body: { battleId: bStart.data.battleId, result: 'win', turns: 4, capturedPetId: bStart.data.enemies[0].petId },
        token,
      }),
    ]);
    const statuses = [f1.status, f2.status].sort();
    assert(statuses[0] === 200 && statuses[1] === 409, `Expected [200, 409], got ${JSON.stringify(statuses)}`);
    console.log('PASS: Atomic battle/finish race protection verified');

    // 11. Gacha & client/sync anti-spoof
    const gacha = await req('/game/gacha/draw', { method: 'POST', body: { tier: 'normal', count: 1 }, token });
    assert(gacha.status === 200 && gacha.data.pulls.length === 1, 'Gacha draw failed');
    const syncRes = await req('/client/sync', {
      method: 'POST',
      body: { accountCode: acct, equippedTitleId: 999999, diamonds: 99999999 },
      token,
    });
    assert(syncRes.status === 200 && syncRes.data.player.equippedTitleId === 0 && syncRes.data.player.diamonds < 99999999,
      'client/sync must reject unlocked title and ignore currency spoof');
    console.log('PASS: Gacha & client/sync anti-spoof verified');

    // 12. Chat anti-spoof
    const chatRes = await req('/client/chat', {
      method: 'POST',
      body: { accountCode: 'FAKE_UNREGISTERED', senderLevel: 999, senderVip: 20, message: 'hi' },
    });
    assert(chatRes.status === 200 && chatRes.data.chatMessage.senderLevel === 1 && chatRes.data.chatMessage.senderVip === 0,
      'Unknown chat sender must default to Lv.1 VIP 0');
    console.log('PASS: Chat anti-spoof verified');

    // Cleanup synthetic test records when running against a shared DB
    if (!USE_MEMORY) {
      await req(`/shop/${createdGood.data.shopGood._id}`, { method: 'DELETE', admin: true });
      await req(`/players/${reg.data.player._id}`, { method: 'DELETE', admin: true });
    }

    console.log('\nALL 12 SMOKE TESTS PASSED!');
  } finally {
    child.kill('SIGTERM');
    await new Promise((r) => setTimeout(r, 400));
    if (mongod) await mongod.stop();
  }
})().catch((err) => {
  console.error(err);
  process.exit(1);
});
