import { useState } from 'react';
import { Library, ListOrdered, LogOut, Menu, Search, Settings, ShieldCheck, User } from 'lucide-react';
import { Link, NavLink, useLocation, useNavigate, useSearchParams } from 'react-router-dom';
import { settingsSections } from './settings-sections';
import { Button } from './ui';
import type { ReactNode } from 'react';

function HeaderSearch() {
    const { pathname } = useLocation();
    const [params, setParams] = useSearchParams();
    const navigate = useNavigate();
    const [draft, setDraft] = useState('');
    const inLibrary = pathname === '/';
    const search = inLibrary ? (params.get('query') ?? '') : draft;
    function updateLibraryQuery(value: string) {
        const next = new URLSearchParams(params);
        if (value) next.set('query', value);
        else next.delete('query');
        next.delete('page');
        setParams(next, { replace: true });
    }
    return (
        <form
            className="header-search"
            role="search"
            onSubmit={(event) => {
                event.preventDefault();
                if (!inLibrary) {
                    const search = draft ? new URLSearchParams({ query: draft }).toString() : '';
                    navigate({ pathname: '/', search });
                }
            }}
        >
            <button type="submit" aria-label="Search">
                <Search size={17} />
            </button>
            <input
                type="search"
                aria-label="Search games"
                placeholder="Search…"
                value={search}
                onChange={(event) =>
                    inLibrary ? updateLibraryQuery(event.target.value) : setDraft(event.target.value)
                }
            />
        </form>
    );
}

export function ShellHeader({
    brand,
    menuOpen,
    openMenu,
    signOut,
}: {
    brand: ReactNode;
    menuOpen: boolean;
    openMenu: () => void;
    signOut: () => void;
}) {
    const { pathname } = useLocation();
    return (
        <header className="shell-header" inert={menuOpen}>
            <div className="header-identity">
                <Button
                    className="mobile-menu icon-button"
                    onClick={openMenu}
                    aria-controls="sidebar"
                    aria-expanded={menuOpen}
                    aria-label="Open navigation"
                >
                    <Menu size={20} />
                </Button>
                <Link to="/" className="header-brand" aria-label="Ludus home">
                    {brand}
                </Link>
            </div>
            <HeaderSearch key={pathname} />
            <div className="header-tools">
                <button
                    className="account-toggle"
                    type="button"
                    popoverTarget="account-panel"
                    aria-label="Account menu"
                >
                    <User size={19} />
                </button>
                <div id="account-panel" popover="auto" className="account-panel">
                    <button
                        type="button"
                        popoverTarget="account-panel"
                        popoverTargetAction="hide"
                        onClick={signOut}
                    >
                        <LogOut size={16} />
                        Sign out
                    </button>
                </div>
            </div>
        </header>
    );
}

export function SidebarNavigation({
    healthCount,
    closeMenu,
}: {
    healthCount: number;
    closeMenu: () => void;
}) {
    const { pathname } = useLocation();
    const system = [
        ['', 'Status & health'],
        ['tasks', 'Tasks'],
        ['backups', 'Backups'],
        ['logs', 'Logs'],
    ];
    const inGame = pathname.startsWith('/games/');
    const inLibrary = inGame || pathname === '/' || pathname === '/add';
    const inActivity = pathname.startsWith('/activity');
    return (
        <nav
            aria-label="Main navigation"
            onClick={(event) => {
                if (event.target instanceof Element && event.target.closest('a')) closeMenu();
            }}
        >
            <div className={inLibrary ? 'nav-group current' : 'nav-group'}>
                <Link to="/" aria-current={pathname === '/' ? 'page' : inLibrary ? 'location' : undefined}>
                    <Library />
                    Library
                </Link>
                {inLibrary && (
                    <NavLink className="nav-child" to="/add">
                        Add game
                    </NavLink>
                )}
            </div>
            <div className={inActivity ? 'nav-group current' : 'nav-group'}>
                <Link to="/activity" aria-current={inActivity ? 'location' : undefined}>
                    <ListOrdered />
                    Activity
                </Link>
                {inActivity && (
                    <>
                        <NavLink className="nav-child" end to="/activity">
                            Queue
                        </NavLink>
                        <NavLink className="nav-child" to="/activity/history">
                            History
                        </NavLink>
                        <NavLink className="nav-child" to="/activity/blocklist">
                            Blocklist
                        </NavLink>
                    </>
                )}
            </div>
            <div className={pathname.startsWith('/settings') ? 'nav-group current' : 'nav-group'}>
                <NavLink end to="/settings">
                    <Settings />
                    Settings
                </NavLink>
                {pathname.startsWith('/settings') &&
                    settingsSections.map(([slug, label]) => (
                        <NavLink className="nav-child" key={slug} to={`/settings/${slug}`}>
                            {label}
                        </NavLink>
                    ))}
            </div>
            <div className={pathname.startsWith('/system') ? 'nav-group current' : 'nav-group'}>
                <Link to="/system">
                    <ShieldCheck />
                    System{healthCount > 0 && <span className="health-count">{healthCount}</span>}
                </Link>
                {pathname.startsWith('/system') &&
                    system.map(([slug, label]) => (
                        <NavLink
                            end
                            className="nav-child"
                            key={slug}
                            to={slug ? `/system/${slug}` : '/system'}
                        >
                            {label}
                        </NavLink>
                    ))}
            </div>
        </nav>
    );
}
