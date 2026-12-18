'use client';

import { AccessGate } from './access-gate';
import { Portal } from './portal';

export default function Home() {
  return <AccessGate>{(lock, guestsEnabled) => <Portal lock={lock} guestsEnabled={guestsEnabled} />}</AccessGate>;
}
