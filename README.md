# Z Square

Z Square is a Pakistani clothing store with a React storefront and an ASP.NET
Core API. The backend is split into Domain, Application, Infrastructure, and
API projects, with SQL Server persistence through Entity Framework Core.

## Features

- Product browsing, search, filtering, and product reviews.
- Live-catalog "Complete the look" recommendations on product and cart pages.
- Occasion-based AI stylist with live, size/color-aware outfit pairings and a total budget cap.
- Cohere-powered RAG shopping assistant grounded in the live product catalog.
- Customer registration and login, cart, saved addresses, checkout, order
  history, and manager-reviewed cancellation requests with customer-visible updates.
- Staff tools for products, variants, stock, images, orders, discounts,
  restocking, sales reporting, and checkout funnel reporting.
- Admin tools for user management, audit history, and review moderation.
- Role-based authorization for customers, managers, and administrators.

## Requirements

- .NET 8 SDK
- SQL Server (LocalDB is the default for local development)
- Node.js and npm

## Run locally

1. Configure the database connection string and JWT signing key as described
   below.
2. Apply the database migrations from the repository root:

   ```powershell
   dotnet ef database update --project ZSquare.Infrastructure --startup-project ZSquare.API
   ```

3. Start the API:

   ```powershell
   dotnet run --project ZSquare.API
   ```

   In Development, the API seeds reference data and development accounts.
   Swagger is available at `/swagger`.

4. In another terminal, start the React app:

   ```powershell
   cd Frontend
   npm install
   npm run dev
   ```

   The frontend uses `http://localhost:5264` as its default API URL. Set
   `VITE_API_BASE_URL` to override it. Add the frontend origin to
   `Cors:AllowedOrigins` if it differs from the configured local origins.

## Configuration

The API reads its SQL Server connection string from
`ConnectionStrings:DefaultConnection`. The checked-in default uses LocalDB.
For other environments, set `ConnectionStrings__DefaultConnection` in the
environment.

Set `Jwt:SigningKey` to a secret of at least 32 characters. For local
development, configure it with user-secrets:

```powershell
dotnet user-secrets set --project ZSquare.API/ZSquare.API.csproj "Jwt:SigningKey" "your-local-secret-at-least-32-characters"
```

Smart search and the RAG shopping assistant use Cohere Chat with the
`command-a-03-2025` model by default. Product retrieval uses Cohere Embed (`embed-v4.0` by
default), cosine similarity, and a process-local embedding cache that updates
when product text changes. The first chat request builds the catalog index;
embedding requests are batched in groups of at most 96. Set `Ai:ApiKey` using
user-secrets for local development:

```powershell
dotnet user-secrets set --project ZSquare.API/ZSquare.API.csproj "Ai:ApiKey" "your-cohere-api-key"
```

For other environments, set `Ai__ApiKey`. Override the models with
`Ai__Model` and `Ai__EmbeddingModel`. The key stays on the server and is never
sent to the frontend. Chat requests are limited to 12 per minute per IP, with
a 45-second Cohere chat timeout. Do not commit API keys or place them in
`appsettings.json`.

The Manager/Admin chat widget is a separate, staff-only assistant backed by
the application database; it does not send inventory, order, or sales data to
Cohere. It can look up exact SKU stock, low/out-of-stock variants, products,
orders, and monthly/yearly sales. It can prepare stock, variant price, and
product activation changes, but only applies them after the manager confirms.
Example requests include `stock for SKU-123`, `show low stock`,
`order 1234`, `sales this month`, `restock SKU-123 by 10`, and
`set price for SKU-123 to 2500`.

Development accounts are seeded when their corresponding password settings
are provided. Configure `Auth:SeedPasswords:Admin`,
`Auth:SeedPasswords:Manager`, and `Auth:SeedPasswords:Customer` with
user-secrets. Their email addresses are `admin@zsquare.local`,
`manager@zsquare.local`, and `customer@zsquare.local`.

## Authentication and security

- Access tokens are JWTs with a 15-minute lifetime. Issuer, audience, lifetime,
  and signing key are validated.
- Refresh tokens are cryptographically random, valid for seven days, and
  stored in the database as SHA-256 hashes. Refresh rotates the token; reuse
  of a revoked token revokes all refresh tokens for that user.
- The refresh token is sent in an HttpOnly, SameSite=Strict cookie. The cookie
  is Secure outside local HTTP development. Access tokens are returned in the
  authentication response.
- Passwords use ASP.NET Core's `PasswordHasher<User>`. Public registration
  always creates a Customer account.
- Login and registration requests are rate limited. CORS allows the origins
  configured in `Cors:AllowedOrigins`.

## Recommendations and order support

The public `POST /api/products/recommendations` endpoint ranks active,
in-stock catalog products using category complements, color, style text, and
price. Its request accepts `productIds`, optional `excludedProductIds`, and a
`limit` from 1 to 12. The product detail and shopping bag pages render optional
image, price, color, stock, and product-link cards; recommendations never add
items to the bag automatically.

The public `/stylist` page lets shoppers choose an occasion, optional style
notes, a total PKR budget, preferred color, and size. Cohere smart search
interprets the occasion and style notes; occasion-specific catalog scoring then
selects up to two different main pieces and pairs them with live recommendations.
The stylist uses active, in-stock variants and their exact prices to enforce
the total budget. Every piece links to its product page, and nothing is added
to the bag automatically. This feature uses existing search and
recommendation APIs and requires no database migration.

Signed-in customers can ask about one of their own orders with
`GET /api/orders/{id}/support` and `POST /api/orders/{id}/support` using
`{ "question": "Where is my order?" }`. Answers are based on that order's
current backend status; order data is not sent to the AI assistant.
`POST /api/orders/{id}/cancellation-requests` accepts an optional reason and
creates a manager-review request. The legacy `POST /api/orders/{id}/cancel`
route remains as an alias for request submission and no longer cancels
immediately. Customers can review request state and manager responses in their
order history and order detail page; pending requests are polled while those
pages are open.

Staff can review requests at `GET /api/manage/cancellation-requests` and decide
with `POST /api/manage/cancellation-requests/{id}/approve` or `/reject`, sending
`{ "confirm": true, "managerResponse": "..." }` for approval (rejection uses
`confirm: false`). Approval requires explicit confirmation and rechecks that
the order is still `Pending` before applying the existing cancellation effects.
The generic manager order-status endpoint cannot cancel an order. Request
decisions are persisted in the additive `OrderCancellationRequests` migration;
apply it with the database migration command in “Run locally”.

## Checkout funnel analytics

The storefront sends whitelisted `view_item`, `add_to_cart`,
`remove_from_cart`, `view_cart`, and `begin_checkout` events to the first-party
`POST /api/analytics/events` endpoint. A random browser-session identifier and
coarse viewport device category support distinct-session counts. The request
does not include authentication credentials, customer IDs, or personal data.
Purchase events are created by the API only after successful order creation,
use the order ID as the unique transaction ID, and derive item details and
totals from persisted order records. The report excludes cancelled orders from
revenue and order count, matching existing sales reports.

Apply the `CheckoutFunnelAnalytics` migration with the database update command
above before deploying the new API. Managers and administrators see the report
on the existing staff dashboard; the existing `StaffOnly` policy protects its
data endpoint. Each stage shows both distinct sessions progressing through
stages in order and the total recorded events, so repeat product views in one
session are visible. The dashboard refreshes automatically every 30 seconds.
Revenue and order count come from server-confirmed, non-cancelled order
records.

The storefront sends events to the configured API in development and
production. In development, events are also logged to the browser console.
Set `VITE_ANALYTICS_DEBUG=true` to switch to console-only mode without sending
events; leave it unset when you want local testing data or production
analytics. No vendor account or client-side analytics SDK is required. Event
rows currently have no automatic retention/cleanup policy, so database
operators should account for continued growth.

Run the backend tests with:

```powershell
dotnet test ZSquare.slnx
```

## Khaadi product import

The API includes an idempotent importer for a Khaadi workbook and its product
images. Configure `Import:ExcelPath` and `Import:ImagesSourcePath` to point to
the workbook and image collection on your machine. Apply all database
migrations before importing, then run:

```powershell
dotnet run --project ZSquare.API -- import
```

The importer maps workbook IDs to product codes, normalizes colors, assigns
categories from product names, creates size variants, and copies up to four
images per product into the API's static image directory. Existing product
codes are skipped. Missing images and unmatched categories are reported in
the import summary. Generated image files are local data and are not committed
to Git.
