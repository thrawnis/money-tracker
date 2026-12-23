import { lazy, createElement, type ComponentType } from 'react';
import StaleVersion from '../components/StaleVersion';

/**
 * A page loaded on demand (its own JS file), so the app starts faster.
 * If the file can't be fetched — usually because a newer version was
 * deployed and the old file is gone, or the connection dropped — a short
 * "Reload" message shows instead of a blank screen. Never reloads by itself.
 */
export function lazyPage<P extends object>(load: () => Promise<{ default: ComponentType<P> }>) {
  return lazy(() => load().catch(() => ({ default: ((() => createElement(StaleVersion)) as unknown) as ComponentType<P> })));
}
