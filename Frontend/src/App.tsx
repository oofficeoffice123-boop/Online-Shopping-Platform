import { Fragment, useEffect, useRef, useState } from 'react'
import { Link, Navigate, Route, Routes, useLocation, useNavigate } from 'react-router-dom'
import { useAuth } from './auth/AuthContext'
import ProtectedRoute from './auth/ProtectedRoute'
import LoginPage from './pages/LoginPage'
import ManagePage from './pages/ManagePage'
import HomePage from './pages/HomePage'
import ProductDetailsPage from './pages/ProductDetailsPage'
import ProductListPage from './pages/ProductListPage'
import StylistPage from './pages/StylistPage'
import RegisterPage from './pages/RegisterPage'
import CartPage from './pages/CartPage'
import CheckoutPage from './pages/CheckoutPage'
import MyOrdersPage from './pages/MyOrdersPage'
import OrderDetailsPage from './pages/OrderDetailsPage'
import OrderConfirmationPage from './pages/OrderConfirmationPage'
import ManageReviewsPage from './pages/ManageReviewsPage'
import ManagerDashboardPage from './pages/ManagerDashboardPage'
import InventoryPage from './pages/InventoryPage'
import AdminUsersPage from './pages/AdminUsersPage'
import AdminAuditLogPage from './pages/AdminAuditLogPage'
import AccessDeniedPage from './pages/AccessDeniedPage'
import { getCart, money, notifyCartUpdated, removeCartItem, setCartQuantity, type Cart } from './pages/shoppingApi'
import { assetUrl } from './pages/productApi'
import { api } from './auth/apiClient'
import type { AllowedPage } from './auth/ProtectedRoute'
import ChatbotWidget from './components/ChatbotWidget'
import ManagerAssistantWidget from './components/ManagerAssistantWidget'
import { trackCartViewed, trackItemRemoved } from './analytics/analytics'

export default function App() {
  const { user, isLoading, logout } = useAuth()
  const navigate = useNavigate()
  const location = useLocation()
  const [cart, setCart] = useState<Cart | null>(null)
  const [cartOwnerId, setCartOwnerId] = useState<number | null>(null)
  const [allowedPages, setAllowedPages] = useState<AllowedPage[]>([])
  const [pagesLoadedForUserId, setPagesLoadedForUserId] = useState<number | null>(null)
  const [pagesError, setPagesError] = useState('')
  const [mobileNavOpen, setMobileNavOpen] = useState(false)
  const [cartDrawerOpen, setCartDrawerOpen] = useState(false)
  const [cartDrawerError, setCartDrawerError] = useState('')
  const [busyCartItem, setBusyCartItem] = useState<number | null>(null)
  const cartDrawerOpenRef = useRef(false)
  const cartDrawerRequestId = useRef(0)
  const pagesLoading = Boolean(user && pagesLoadedForUserId !== user.userId)

  useEffect(() => {
    let active = true
    if (!user) {
      setAllowedPages([])
      setPagesLoadedForUserId(null)
      setPagesError('')
      return () => { active = false }
    }

    setAllowedPages([])
    setPagesError('')
    void api.get<AllowedPage[]>('/api/pages/my-pages')
      .then(({ data }) => {
        if (active) {
          setAllowedPages(data)
          setPagesLoadedForUserId(user.userId)
        }
      })
      .catch(() => {
        if (active) {
          setAllowedPages([])
          setPagesError('Page access could not be loaded. Refresh and try again.')
          setPagesLoadedForUserId(user.userId)
        }
      })
    return () => { active = false }
  }, [user])

  useEffect(() => {
    window.scrollTo(0, 0)
  }, [location.pathname, location.search])

  useEffect(() => {
    const closeOtherMenus = (event: PointerEvent) => {
      const target = event.target as Node
      document.querySelectorAll<HTMLDetailsElement>('.auth-nav details[open]').forEach(menu => {
        if (!menu.contains(target)) menu.open = false
      })
    }
    const closeMenusOnEscape = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        document.querySelectorAll<HTMLDetailsElement>('.auth-nav details[open]').forEach(menu => { menu.open = false })
        closeCartDrawer()
      }
    }
    document.addEventListener('pointerdown', closeOtherMenus)
    document.addEventListener('keydown', closeMenusOnEscape)
    return () => {
      document.removeEventListener('pointerdown', closeOtherMenus)
      document.removeEventListener('keydown', closeMenusOnEscape)
    }
  }, [])

  useEffect(() => {
    let active = true
    async function refreshCart() {
      if (user?.role !== 'Customer') {
        setCart(null)
        setCartOwnerId(null)
        return
      }
      try {
        const current = await getCart()
        if (active) {
          setCart(current)
          setCartOwnerId(user.userId)
        }
      } catch {
        if (active) {
          setCart(null)
          setCartOwnerId(user.userId)
        }
      }
    }
    void refreshCart()
    const update = () => void refreshCart()
    window.addEventListener('z-square-cart-updated', update)
    return () => {
      active = false
      window.removeEventListener('z-square-cart-updated', update)
    }
  }, [user])

  async function signOut() {
    await logout()
    navigate('/', { replace: true, state: null })
  }

  async function changeCartQuantity(cartItemId: number, quantity: number) {
    setBusyCartItem(cartItemId)
    setCartDrawerError('')
    try {
      setCart(await setCartQuantity(cartItemId, quantity))
      notifyCartUpdated()
    } catch {
      setCartDrawerError('Stock changed. Please review your bag and try again.')
      try { setCart(await getCart()) } catch { /* Keep the current drawer contents visible. */ }
    } finally {
      setBusyCartItem(null)
    }
  }

  function closeCartDrawer() {
    cartDrawerOpenRef.current = false
    cartDrawerRequestId.current++
    setCartDrawerOpen(false)
  }

  async function openCartDrawer() {
    if (cartDrawerOpenRef.current) return
    cartDrawerOpenRef.current = true
    const requestId = ++cartDrawerRequestId.current
    setCartDrawerOpen(true)
    setCartDrawerError('')
    try {
      const currentCart = await getCart()
      if (!cartDrawerOpenRef.current || requestId !== cartDrawerRequestId.current) return
      setCart(currentCart)
      setCartOwnerId(user?.userId ?? null)
      trackCartViewed(currentCart)
    } catch {
      if (cartDrawerOpenRef.current && requestId === cartDrawerRequestId.current)
        setCartDrawerError('Your bag could not be loaded. Please close and try again.')
    }
  }

  async function removeFromCart(cartItemId: number) {
    setBusyCartItem(cartItemId)
    setCartDrawerError('')
    try {
      const removedItem = cart?.items.find(item => item.cartItemId === cartItemId)
      await removeCartItem(cartItemId)
      if (removedItem) trackItemRemoved(removedItem)
      setCart(await getCart())
      notifyCartUpdated()
    } catch {
      setCartDrawerError('That item could not be removed. Please try again.')
    } finally {
      setBusyCartItem(null)
    }
  }

  return <>
    <header className={`auth-nav${mobileNavOpen ? ' auth-nav-expanded' : ''}`}>
      <button className="auth-mobile-toggle" type="button" aria-label="Toggle navigation" aria-expanded={mobileNavOpen} onClick={() => setMobileNavOpen(open => !open)}>{'\u2630'}</button>
      <Link to="/" className="auth-brand">Z SQUARE</Link>
      <nav aria-label="Main navigation" onClick={event => {
        setMobileNavOpen(false)
        if ((event.target as HTMLElement).closest('a')) event.currentTarget.querySelectorAll<HTMLDetailsElement>('details[open]').forEach(menu => { menu.open = false })
      }}>
        {user?.role === 'Manager' || user?.role === 'Admin' ? <>
          {allowedPages.filter(page => page.route === '/manage/dashboard').map(page => <Link key={page.pageId} className={location.pathname === page.route ? 'active' : ''} to={page.route}>Dashboard</Link>)}
          <details className="auth-nav-group"><summary>Catalog</summary><div className="auth-nav-dropdown">
            {allowedPages.filter(page => ['/manage', '/manage/inventory', '/manage/reviews'].includes(page.route)).map(page => <Link key={page.pageId} className={location.pathname === page.route ? 'active' : ''} to={page.route}>{page.route === '/manage' ? 'Manage products' : page.route === '/manage/inventory' ? 'Inventory' : 'Review moderation'}</Link>)}
          </div></details>
          {user.role === 'Admin' && <details className="auth-nav-group"><summary>Administration</summary><div className="auth-nav-dropdown">
            {allowedPages.filter(page => ['/admin/users', '/admin/audit-logs'].includes(page.route)).map(page => <Link key={page.pageId} className={location.pathname === page.route ? 'active' : ''} to={page.route}>{page.route === '/admin/users' ? 'User management' : 'Audit log'}</Link>)}
          </div></details>}
          <Link to="/">View storefront</Link>
        </> : <><Link className={location.pathname === '/' ? 'active' : ''} to="/">Home</Link><Link className={location.pathname.startsWith('/products') ? 'active' : ''} to="/products">Shop</Link><Link className={location.pathname === '/stylist' ? 'active' : ''} to="/stylist">AI Stylist</Link>
        </>}
      </nav>
      <div className="auth-account">
        {isLoading ? <span className="auth-nav-muted">Restoring session</span> : user?.role === 'Customer' ? <>
          <Link className="auth-icon-link" to="/products" aria-label="Search products" title="Search"><span className="search-icon" aria-hidden="true" /></Link>
          {allowedPages.some(page => page.route === '/cart') && <button className="auth-icon-link auth-bag-link" type="button" aria-label="Open bag" aria-expanded={cartDrawerOpen} aria-controls="cart-drawer" title="Bag" onClick={() => void openCartDrawer()}><i className="bag-icon" aria-hidden="true" />{cartOwnerId === user.userId && cart?.items.length ? <span>{cart.items.reduce((sum, item) => sum + item.quantity, 0)}</span> : null}</button>}
          <details><summary className="auth-profile-trigger" aria-label="Open profile menu"><span className="auth-avatar" aria-hidden="true">{user.fullName.slice(0, 1).toUpperCase()}</span></summary><div className="auth-profile-menu"><small>{user.fullName}</small>{allowedPages.filter(page => page.route === '/orders' || page.route === '/cart').map(page => <Link key={page.pageId} to={page.route}>{page.route === '/cart' ? 'Bag / Cart' : page.name}</Link>)}<button type="button" onClick={() => void signOut()}>Sign out</button></div></details>
        </> : user ? <details><summary className="auth-profile-trigger"><span className="auth-avatar" aria-hidden="true">{user.fullName.slice(0, 1).toUpperCase()}</span><span>{user.fullName} · {user.role}</span></summary><div className="auth-profile-menu"><small>{user.fullName} · {user.role}</small><button type="button" onClick={() => void signOut()}>Sign out</button></div></details>
          : <><Link to="/login">Sign in</Link><Link className="register-link" to="/register">Join</Link></>}
      </div>
    </header>

    {cartDrawerOpen && user?.role === 'Customer' && <div className="cart-drawer-backdrop" onMouseDown={event => { if (event.target === event.currentTarget) closeCartDrawer() }}>
      <aside className="cart-drawer" id="cart-drawer" role="dialog" aria-modal="true" aria-labelledby="cart-drawer-title">
        <header className="cart-drawer-header"><div><h2 id="cart-drawer-title">Your bag</h2></div><button type="button" className="cart-drawer-close" aria-label="Close bag" onClick={closeCartDrawer}>×</button></header>
        {cartDrawerError && <p className="cart-drawer-error" role="alert">{cartDrawerError}</p>}
        {!cart ? <p className="cart-drawer-empty">Your bag could not be loaded. Please close and try again.</p> : cart.items.length === 0 ? <div className="cart-drawer-empty"><p>Your bag is empty.</p><Link to="/products" onClick={closeCartDrawer}>Browse the collection</Link></div> : <>
          <div className="cart-drawer-items">{cart.items.map(item => <article className="cart-drawer-item" key={item.cartItemId}>
            <Link className="cart-drawer-image" to={`/products/${item.productId}`} onClick={closeCartDrawer}>{item.imageUrl ? <img src={assetUrl(item.imageUrl) ?? ''} alt={item.productName} /> : <span aria-hidden="true">Z</span>}</Link>
            <div className="cart-drawer-item-info"><Link to={`/products/${item.productId}`} onClick={closeCartDrawer}>{item.productName}</Link><small>{item.color} · {item.size}</small><strong>{money(item.lineTotal)}</strong><div className="cart-drawer-quantity"><button type="button" aria-label={`Decrease quantity of ${item.productName}`} disabled={busyCartItem === item.cartItemId || item.quantity <= 1} onClick={() => void changeCartQuantity(item.cartItemId, item.quantity - 1)}>−</button><span>{item.quantity}</span><button type="button" aria-label={`Increase quantity of ${item.productName}`} disabled={busyCartItem === item.cartItemId} onClick={() => void changeCartQuantity(item.cartItemId, item.quantity + 1)}>+</button><button type="button" className="cart-drawer-remove" disabled={busyCartItem === item.cartItemId} onClick={() => void removeFromCart(item.cartItemId)}>Remove</button></div></div>
          </article>)}</div>
          <footer className="cart-drawer-footer"><p><span>Subtotal</span><strong>{money(cart.subtotal)}</strong></p>{allowedPages.some(page => page.route === '/checkout') && <Link className="cart-drawer-checkout" to="/checkout" onClick={closeCartDrawer}>Continue to checkout</Link>}<Link className="cart-drawer-view" to="/cart" onClick={closeCartDrawer}>View full bag</Link></footer>
        </>}
      </aside>
    </div>}

    <Fragment key={user ? `${user.userId}:${user.role}` : 'anonymous'}><Routes>
      <Route path="/" element={<HomePage />} />
      <Route path="/products" element={<ProductListPage />} />
      <Route path="/stylist" element={<StylistPage />} />
      <Route path="/products/:id" element={<ProductDetailsPage />} />
      <Route path="/cart" element={<ProtectedRoute allowedPages={allowedPages} pagesLoading={pagesLoading} pagesError={pagesError}><CartPage /></ProtectedRoute>} />
      <Route path="/checkout" element={<ProtectedRoute allowedPages={allowedPages} pagesLoading={pagesLoading} pagesError={pagesError}><CheckoutPage /></ProtectedRoute>} />
      <Route path="/orders" element={<ProtectedRoute allowedPages={allowedPages} pagesLoading={pagesLoading} pagesError={pagesError}><MyOrdersPage /></ProtectedRoute>} />
      <Route path="/orders/:id/confirmation" element={<ProtectedRoute allowedPages={allowedPages} pagesLoading={pagesLoading} pagesError={pagesError}><OrderConfirmationPage /></ProtectedRoute>} />
      <Route path="/orders/:id" element={<ProtectedRoute allowedPages={allowedPages} pagesLoading={pagesLoading} pagesError={pagesError}><OrderDetailsPage /></ProtectedRoute>} />
      <Route path="/login" element={<LoginPage />} />
      <Route path="/register" element={<RegisterPage />} />
      <Route path="/manage" element={<ProtectedRoute allowedPages={allowedPages} pagesLoading={pagesLoading} pagesError={pagesError}><ManagePage /></ProtectedRoute>} />
      <Route path="/manage/dashboard" element={<ProtectedRoute allowedPages={allowedPages} pagesLoading={pagesLoading} pagesError={pagesError}><ManagerDashboardPage /></ProtectedRoute>} />
      <Route path="/manage/inventory" element={<ProtectedRoute allowedPages={allowedPages} pagesLoading={pagesLoading} pagesError={pagesError}><InventoryPage /></ProtectedRoute>} />
      <Route path="/manage/reviews" element={<ProtectedRoute allowedPages={allowedPages} pagesLoading={pagesLoading} pagesError={pagesError}><ManageReviewsPage /></ProtectedRoute>} />
      <Route path="/admin/users" element={<ProtectedRoute allowedPages={allowedPages} pagesLoading={pagesLoading} pagesError={pagesError}><AdminUsersPage /></ProtectedRoute>} />
      <Route path="/admin/audit-logs" element={<ProtectedRoute allowedPages={allowedPages} pagesLoading={pagesLoading} pagesError={pagesError}><AdminAuditLogPage /></ProtectedRoute>} />
      <Route path="/access-denied" element={<AccessDeniedPage />} />
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes></Fragment>
    {user?.role === 'Manager' || user?.role === 'Admin'
      ? <ManagerAssistantWidget />
      : <ChatbotWidget />}
  </>
}
import './App.css'
import './pages/Browse.css'
