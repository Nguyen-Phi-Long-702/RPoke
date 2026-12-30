const mongoose = require('mongoose');

const PlayerSchema = new mongoose.Schema(
  {
    accountCode: { type: String, required: true, unique: true, index: true },
    trainerName: { type: String, default: 'AshKetchum', index: true },
    level: { type: Number, default: 30 },
    vipLevel: { type: Number, default: 0 },
    diamonds: { type: Number, default: 10435 },
    gold: { type: Number, default: 47420 },
    stamina: { type: Number, default: 100 },
    maxStamina: { type: Number, default: 100 },
    arenaCoins: { type: Number, default: 650 },
    guildCoins: { type: Number, default: 1200 },
    flashCoins: { type: Number, default: 450 },
    combatPower: { type: Number, default: 284650, index: true },
    pokedexCount: { type: Number, default: 0 },
    guildName: { type: String, default: 'Hector League' },
    signaturePokemon: { type: String, default: 'Mega Charizard X' },
    isBanned: { type: Boolean, default: false },
    claimedKeys: { type: [String], default: [] },
    unlockedTitles: { type: [Number], default: [] },
    equippedTitleId: { type: Number, default: 0 },
    firstLoginAt: { type: Date, default: Date.now },
    // Auth & Starter Selection
    passwordHash: { type: String, default: '' },
    passwordSalt: { type: String, default: '' },
    authToken: { type: String, default: '', index: true },
    starterSelected: { type: Boolean, default: false },
    selectedCharacterKey: { type: String, default: 'HT_ZJ_ZhuJueNan' },
    selectedCharacterName: { type: String, default: 'Red' },
    starterPetId: { type: Number, default: 20461 },
    // Progression, Inventory, Team & Quests
    exp: { type: Number, default: 1180 },
    expMax: { type: Number, default: 2600 },
    ownedPetIds: { type: [Number], default: [] },
    bagCounts: { type: mongoose.Schema.Types.Mixed, default: {} },
    activeQuests: { type: [mongoose.Schema.Types.Mixed], default: [] },
    completedQuestIds: { type: [Number], default: [] },
    battleWins: { type: Number, default: 0 },
    battleLosses: { type: Number, default: 0 },
    totalBattles: { type: Number, default: 0 },
    activeMountName: { type: String, default: '' },
    activeCompanionPetId: { type: Number, default: 0 },
  },
  { timestamps: true }
);
PlayerSchema.index({ updatedAt: -1 });
PlayerSchema.index({ combatPower: -1, level: -1 });

const BattleLogSchema = new mongoose.Schema(
  {
    battleId: { type: String, required: true, unique: true, index: true },
    accountCode: { type: String, required: true, index: true },
    trainerName: { type: String, default: '' },
    mode: { type: String, default: 'wild', index: true }, // wild, story, trial, arena, boss
    stageLabel: { type: String, default: '' },
    enemySummary: { type: String, default: '' },
    enemyPetIds: { type: [Number], default: [] },
    status: { type: String, default: 'started', index: true }, // started, finalizing, win, lose, flee
    turns: { type: Number, default: 0 },
    capturedPetId: { type: Number, default: 0 },
    rewardGold: { type: Number, default: 0 },
    rewardDiamonds: { type: Number, default: 0 },
    rewardExp: { type: Number, default: 0 },
    finishedAt: { type: Date, default: null },
  },
  { timestamps: true }
);
BattleLogSchema.index({ createdAt: -1 });

const GameEventSchema = new mongoose.Schema(
  {
    id: { type: Number, default: 0 },
    name: { type: String, required: true },
    desc: { type: String, default: '' },
    type: { type: String, default: 'ECarnival' },
    bannerType: { type: String, default: 'Festival' },
    rewardDiamonds: { type: Number, default: 300 },
    rewardGold: { type: Number, default: 50000 },
    rewardStamina: { type: Number, default: 60 },
    rewardItemName: { type: String, default: '' },
    rewardItemCount: { type: Number, default: 0 },
    startTime: { type: String, default: '' },
    endTime: { type: String, default: '' },
    isActive: { type: Boolean, default: true, index: true },
  },
  { timestamps: true }
);
GameEventSchema.index({ isActive: 1, createdAt: -1 });

const AnnouncementSchema = new mongoose.Schema(
  {
    title: { type: String, required: true },
    content: { type: String, required: true },
    priority: { type: String, default: 'Important' },
    active: { type: Boolean, default: true, index: true },
  },
  { timestamps: true }
);
AnnouncementSchema.index({ active: 1, createdAt: -1 });

const ServerMailSchema = new mongoose.Schema(
  {
    id: { type: Number, default: 0 },
    targetAccountCode: { type: String, default: 'ALL', index: true },
    title: { type: String, required: true },
    sender: { type: String, default: 'Dr.Syca' },
    content: { type: String, required: true },
    attSummary: { type: String, default: '' },
    rewardDiamonds: { type: Number, default: 200 },
    rewardGold: { type: Number, default: 25000 },
  },
  { timestamps: true }
);
ServerMailSchema.index({ targetAccountCode: 1, createdAt: -1 });

const ShopGoodSchema = new mongoose.Schema(
  {
    id: { type: Number, default: 0 },
    itemId: { type: Number, default: 10001 },
    name: { type: String, required: true },
    coin: { type: Number, default: 0 },
    rmb: { type: Number, default: 50 },
    pvp: { type: Number, default: 0 },
    guild: { type: Number, default: 0 },
    iconKey: { type: String, default: '' },
    isActive: { type: Boolean, default: true },
  },
  { timestamps: true }
);
ShopGoodSchema.index({ isActive: 1, createdAt: -1 });

const ChatMessageSchema = new mongoose.Schema(
  {
    accountCode: { type: String, default: '' },
    channel: { type: String, default: 'World', index: true },
    senderName: { type: String, required: true },
    senderLevel: { type: Number, default: 30 },
    senderVip: { type: Number, default: 0 },
    message: { type: String, required: true },
  },
  { timestamps: true }
);
ChatMessageSchema.index({ createdAt: -1 });

const ActivityRewardSubSchema = new mongoose.Schema(
  {
    rewardType: { type: Number, default: 2 }, // 2=Currency, 0=Item, 4=Title
    rewardId: { type: Number, default: 1 },
    name: { type: String, default: 'Diamonds' },
    num: { type: Number, default: 100 },
    quality: { type: Number, default: 4 },
    iconKey: { type: String, default: 'icon_zuanshi' },
  },
  { _id: false }
);

const ActivityTaskSubSchema = new mongoose.Schema(
  {
    taskId: { type: Number, default: 1 },
    title: { type: String, required: true },
    cond1: { type: Number, default: 0 },
    cond2: { type: Number, default: 0 },
    target: { type: Number, default: 1 },
    rewards: { type: [ActivityRewardSubSchema], default: [] },
  },
  { _id: false }
);

const ActivityCategorySchema = new mongoose.Schema(
  {
    id: { type: Number, default: 0, index: true },
    type: { type: String, default: 'ECharge' },
    name: { type: String, required: true },
    desc: { type: String, default: '' },
    bannerKey: { type: String, default: 'default' },
    isPermanent: { type: Boolean, default: true },
    spanMinutes: { type: Number, default: 0 },
    sortOrder: { type: Number, default: 0, index: true },
    isActive: { type: Boolean, default: true, index: true },
    tasks: { type: [ActivityTaskSubSchema], default: [] },
  },
  { timestamps: true }
);

const SevenDayRewardSubSchema = new mongoose.Schema(
  {
    rewardType: { type: Number, default: 0 },
    rewardId: { type: Number, default: 1 },
    name: { type: String, default: 'Reward' },
    num: { type: Number, default: 1 },
    quality: { type: Number, default: 3 },
    iconKey: { type: String, default: '' },
    hasBlueFlame: { type: Boolean, default: false },
  },
  { _id: false }
);

const SevenDayGiftSchema = new mongoose.Schema(
  {
    day: { type: Number, required: true, unique: true, index: true },
    label: { type: String, default: 'Day 1' },
    rewards: { type: [SevenDayRewardSubSchema], default: [] },
  },
  { timestamps: true }
);

module.exports = {
  Player: mongoose.model('Player', PlayerSchema),
  GameEvent: mongoose.model('GameEvent', GameEventSchema),
  ActivityCategory: mongoose.model('ActivityCategory', ActivityCategorySchema),
  SevenDayGift: mongoose.model('SevenDayGift', SevenDayGiftSchema),
  Announcement: mongoose.model('Announcement', AnnouncementSchema),
  ServerMail: mongoose.model('ServerMail', ServerMailSchema),
  ShopGood: mongoose.model('ShopGood', ShopGoodSchema),
  ChatMessage: mongoose.model('ChatMessage', ChatMessageSchema),
  BattleLog: mongoose.model('BattleLog', BattleLogSchema),
};
