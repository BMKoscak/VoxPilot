import test from 'node:test';
import assert from 'node:assert/strict';
import { openingSimilarity, soundKey } from '../../src/phonetic.js';
import { WAKE_LIMITS } from '../../src/whisper.js';

const accepted = WAKE_LIMITS.similarity;

test('sound keys ignore spelling', () => {
  assert.equal(soundKey('Zbudi se!'), soundKey('zbudise'));
  assert.equal(soundKey('Chrome'), soundKey('krom') + 'e');
  assert.equal(soundKey('žogica'), soundKey('zogika'));
});

test('hears the wake phrase however it is written', () => {
  for (const text of ['Hey, Pilot.', 'hey pilot open chrome', 'Hej pilot', 'Hey pilots', 'OK, hey pilot, scroll down'])
    assert.ok(openingSimilarity(text, 'hey pilot') >= accepted, `${text}: ${openingSimilarity(text, 'hey pilot')}`);
  for (const text of ['Zbudi se.', 'Zbudise', 'Z budi se', 'Budi se', 'Zbudi se in odpri Chrome'])
    assert.ok(openingSimilarity(text, 'zbudi se') >= accepted, `${text}: ${openingSimilarity(text, 'zbudi se')}`);
});

test('ordinary talk does not wake it', () => {
  for (const text of ['The pilot said hello', 'Hey, how are you?', 'I need a pilot program', 'They piled it up', 'Hey Peter', ''])
    assert.ok(openingSimilarity(text, 'hey pilot') < accepted, `${text}: ${openingSimilarity(text, 'hey pilot')}`);
  for (const text of ['Zamujamo spet', 'Kaj pa ti', 'Vsi ljudje', 'Zgodi se tudi to'])
    assert.ok(openingSimilarity(text, 'zbudi se') < accepted, `${text}: ${openingSimilarity(text, 'zbudi se')}`);
});
