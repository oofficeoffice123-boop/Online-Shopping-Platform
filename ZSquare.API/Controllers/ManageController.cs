using System.Data;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ZSquare.Application.Analytics;
using ZSquare.API.Security;
using ZSquare.Domain;
using ZSquare.Infrastructure;
using ZSquare.Application.Search;
using System.Text.Json;

namespace ZSquare.API.Controllers;

[ApiController]
[Route("api/manage")]
public sealed class ManageController(AppDbContext db, IWebHostEnvironment env, ILogger<ManageController> log) : ControllerBase
{
    [HttpGet("products"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> Products([FromQuery] int page = 1, [FromQuery] int pageSize = 20, string? search = null,
        int? categoryId = null, bool? active = null, CancellationToken ct = default)
    {
        page = Math.Max(page, 1); pageSize = Math.Clamp(pageSize, 1, 100);
        var q = db.Products.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(p => p.Name.Contains(search) || p.ProductCode.Contains(search));
        if (categoryId.HasValue) q = q.Where(p => p.CategoryId == categoryId.Value);
        if (active.HasValue) q = q.Where(p => p.IsActive == active.Value);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderBy(p => p.Name).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new { p.ProductId, p.ProductCode, p.Name, p.Description, p.CategoryId, Category = p.Category.Name,
                p.BasePrice, p.IsActive, p.Images }).ToListAsync(ct);
        return Ok(new { items = rows.Select(p => new { p.ProductId, p.ProductCode, p.Name, p.Description, p.CategoryId,
            p.Category, p.BasePrice, p.IsActive, images = p.Images.OrderBy(i => i.SortOrder).Select(i => new { i.ImageId, i.Url, i.IsPrimary, i.SortOrder }) }), page, pageSize, totalCount = total });
    }

    [HttpGet("inventory"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> Inventory(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        string? search = null,
        int? categoryId = null,
        string? stock = null,
        string? sort = null,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var inventory = db.ProductVariants.AsNoTracking()
            .Where(variant => !variant.IsDeleted && !variant.Product.IsDeleted);
        var summary = new
        {
            variantCount = await inventory.CountAsync(ct),
            totalUnits = await inventory.SumAsync(variant => (int?)variant.StockQty, ct) ?? 0,
            lowStockCount = await inventory.CountAsync(variant => variant.StockQty >= 1 && variant.StockQty < 10, ct),
            outOfStockCount = await inventory.CountAsync(variant => variant.StockQty == 0, ct)
        };

        var query = inventory;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(variant => variant.Product.Name.Contains(term) ||
                variant.Product.ProductCode.Contains(term) || variant.SKU.Contains(term));
        }
        if (categoryId.HasValue)
            query = query.Where(variant => variant.Product.CategoryId == categoryId.Value);
        query = stock?.ToLowerInvariant() switch
        {
            "low" => query.Where(variant => variant.StockQty >= 1 && variant.StockQty < 10),
            "out" => query.Where(variant => variant.StockQty == 0),
            "healthy" => query.Where(variant => variant.StockQty >= 10),
            _ => query
        };

        var totalCount = await query.CountAsync(ct);
        var ordered = sort?.ToLowerInvariant() switch
        {
            "name" => query.OrderBy(v => v.Product.Name),
            "price" => query.OrderBy(v => v.PriceOverride ?? v.Product.BasePrice),
            "stock-desc" => query.OrderByDescending(v => v.StockQty),
            "stock" => query.OrderBy(v => v.StockQty),
            _ => query.OrderBy(v => v.StockQty).ThenBy(v => v.Product.Name)
        };
        var items = await ordered.ThenBy(variant => variant.SKU)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(variant => new
            {
                variant.VariantId,
                variant.ProductId,
                productCode = variant.Product.ProductCode,
                productName = variant.Product.Name,
                category = variant.Product.Category.Name,
                variant.SKU,
                size = variant.Size.Label,
                color = variant.Color.Name,
                variant.StockQty,
                price = variant.PriceOverride ?? variant.Product.BasePrice,
                variant.DiscountPercent,
                productActive = variant.Product.IsActive,
                variantActive = variant.IsActive,
                imageUrl = variant.Product.Images.OrderBy(image => image.SortOrder).Select(image => image.Url).FirstOrDefault(),
                rowVersion = Convert.ToBase64String(variant.RowVersion)
            })
            .ToListAsync(ct);

        return Ok(new { items, page, pageSize, totalCount, summary });
    }

    [HttpPost("products"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> CreateProduct(ProductRequest r, [FromServices] IValidator<ProductRequest> validator, CancellationToken ct)
    {
        var errors = await Validate(validator, r, ct); if (errors != null) return errors;
        if (await db.Products.AnyAsync(p => p.ProductCode == r.ProductCode.Trim(), ct)) return ConflictProblem("ProductCode is already in use.");
        if (!await db.Categories.AnyAsync(c => c.CategoryId == r.CategoryId, ct)) return ValidationProblem(new Dictionary<string,string[]> { ["categoryId"] = ["Category does not exist."] });
        var p = new Product { ProductCode = r.ProductCode.Trim(), Name = r.Name.Trim(), Description = r.Description?.Trim(), CategoryId = r.CategoryId, BasePrice = r.BasePrice };
        db.Products.Add(p); await db.SaveChangesAsync(ct); Log("product.create", p.ProductId);
        return Created($"/api/manage/products/{p.ProductId}", ProductDto(p));
    }

    [HttpPut("products/{id:int}"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> UpdateProduct(int id, ProductRequest r, [FromServices] IValidator<ProductRequest> validator, CancellationToken ct)
    {
        var errors = await Validate(validator, r, ct); if (errors != null) return errors;
        var p = await db.Products.FindAsync([id], ct); if (p == null) return NotFound();
        if (await db.Products.AnyAsync(x => x.ProductId != id && x.ProductCode == r.ProductCode.Trim(), ct)) return ConflictProblem("ProductCode is already in use.");
        if (!await db.Categories.AnyAsync(c => c.CategoryId == r.CategoryId, ct)) return ValidationProblem(new Dictionary<string,string[]> { ["categoryId"] = ["Category does not exist."] });
        p.ProductCode = r.ProductCode.Trim(); p.Name = r.Name.Trim(); p.Description = r.Description?.Trim(); p.CategoryId = r.CategoryId; p.BasePrice = r.BasePrice; p.UpdatedAt = PakistanClock.Now; p.UpdatedBy = User.GetUserId();
        await db.SaveChangesAsync(ct); Log("product.update", id); return Ok(ProductDto(p));
    }

    [HttpPatch("products/{id:int}/active"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> SetProductActive(int id, ActiveRequest r, [FromServices] IValidator<ActiveRequest> validator, CancellationToken ct)
    { var errors = await Validate(validator, r, ct); if(errors!=null)return errors; var p=await db.Products.FindAsync([id],ct); if(p==null)return NotFound(); p.IsActive=r.IsActive; p.UpdatedAt=PakistanClock.Now; p.UpdatedBy=User.GetUserId(); await db.SaveChangesAsync(ct); Log("product.active",id); return Ok(ProductDto(p)); }

    [HttpDelete("products/{id:int}"), Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> DeleteProduct(int id, CancellationToken ct)
    {
        var p = await db.Products.Include(x=>x.Images).Include(x=>x.Variants).Include(x=>x.Reviews).SingleOrDefaultAsync(x=>x.ProductId==id,ct); if(p==null)return NotFound();
        if(await db.OrderItems.AnyAsync(i=>i.Variant.ProductId==id,ct)) return ConflictProblem("This product appears in an order. Deactivate it instead.");
        var files=p.Images.Select(i=>PhysicalImagePath(i.Url)).Where(x=>x!=null).ToArray();
        db.Reviews.RemoveRange(p.Reviews); db.Products.Remove(p); await db.SaveChangesAsync(ct); foreach(var f in files) if(System.IO.File.Exists(f!)) System.IO.File.Delete(f!);
        Log("product.delete",id); return NoContent();
    }

    [HttpPost("products/{id:int}/variants"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> CreateVariant(int id, VariantCreateRequest r, [FromServices] IValidator<VariantCreateRequest> validator, CancellationToken ct)
    {
        var errors=await Validate(validator,r,ct); if(errors!=null)return errors;
        var p=await db.Products.FindAsync([id],ct); if(p==null)return NotFound();
        var size=await db.Sizes.FindAsync([r.SizeId],ct); var color=await db.Colors.FindAsync([r.ColorId],ct);
        if(size==null||color==null)return ValidationProblem(new Dictionary<string,string[]> { ["sizeId/colorId"]=["Size and color must exist."] });
        var sku=string.IsNullOrWhiteSpace(r.Sku)?$"{p.ProductCode}-{size.Label}-{color.Name}":r.Sku.Trim();
        if(await db.ProductVariants.AnyAsync(v=>v.ProductId==id&&v.SizeId==r.SizeId&&v.ColorId==r.ColorId,ct))return ConflictProblem("This product already has that size and color.");
        if(await db.ProductVariants.AnyAsync(v=>v.SKU==sku,ct))return ConflictProblem("SKU is already in use.");
        var v=new ProductVariant{ProductId=id,SizeId=r.SizeId,ColorId=r.ColorId,SKU=sku,PriceOverride=r.PriceOverride,StockQty=r.StockQty}; db.ProductVariants.Add(v); await db.SaveChangesAsync(ct); Log("variant.create",v.VariantId); return Created($"/api/manage/variants/{v.VariantId}",VariantDto(v));
    }

    [HttpGet("products/{id:int}/variants"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> Variants(int id,CancellationToken ct){if(!await db.Products.AnyAsync(p=>p.ProductId==id,ct))return NotFound();return Ok(await db.ProductVariants.AsNoTracking().Where(v=>v.ProductId==id).OrderBy(v=>v.SKU).Select(v=>new{v.VariantId,v.ProductId,v.SizeId,v.ColorId,v.SKU,v.PriceOverride,v.StockQty,rowVersion=Convert.ToBase64String(v.RowVersion),size=v.Size.Label,color=v.Color.Name}).ToListAsync(ct));}

    [HttpPut("variants/{id:int}"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> UpdateVariant(int id, VariantUpdateRequest r, [FromServices] IValidator<VariantUpdateRequest> validator, CancellationToken ct)
    { var errors=await Validate(validator,r,ct);if(errors!=null)return errors;var v=await db.ProductVariants.FindAsync([id],ct);if(v==null)return NotFound();if(!TrySetVersion(v,r.RowVersion))return ConflictProblem("Invalid or stale variant RowVersion. Refresh and retry.");v.PriceOverride=r.PriceOverride;v.StockQty=r.StockQty;v.UpdatedAt=PakistanClock.Now;v.UpdatedBy=User.GetUserId();try{await db.SaveChangesAsync(ct);}catch(DbUpdateConcurrencyException){return ConflictProblem("Variant changed concurrently. Refresh and retry.");}Log("variant.update",id);return Ok(VariantDto(v)); }

    [HttpDelete("variants/{id:int}"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> DeleteVariant(int id,CancellationToken ct){var v=await db.ProductVariants.FindAsync([id],ct);if(v==null)return NotFound();if(await db.OrderItems.AnyAsync(i=>i.VariantId==id,ct))return ConflictProblem("This variant appears in an order. Set its stock to 0 instead.");db.ProductVariants.Remove(v);await db.SaveChangesAsync(ct);Log("variant.delete",id);return NoContent();}

    [HttpPatch("variants/{id:int}/stock"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> Stock(int id, StockRequest r, [FromServices] IValidator<StockRequest> validator, CancellationToken ct)
    { var errors=await Validate(validator,r,ct);if(errors!=null)return errors;var v=await db.ProductVariants.FindAsync([id],ct);if(v==null)return NotFound();if(!TrySetVersion(v,r.RowVersion))return ConflictProblem("Invalid or stale variant RowVersion. Refresh and retry.");var next=r.Set??(long)v.StockQty+r.Delta!.Value;if(next<0||next>int.MaxValue)return ConflictProblem("Stock adjustment would result in an invalid quantity.");v.StockQty=(int)next;v.UpdatedAt=PakistanClock.Now;v.UpdatedBy=User.GetUserId();try{await db.SaveChangesAsync(ct);}catch(DbUpdateConcurrencyException){return ConflictProblem("Stock changed concurrently. Refresh and retry.");}Log("variant.stock",id);return Ok(VariantDto(v)); }

    [HttpGet("orders"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> Orders([FromQuery]int page=1,[FromQuery]int pageSize=20,string? status=null,DateTime? from=null,DateTime? to=null,int? orderId=null,string? email=null,CancellationToken ct=default)
    { page=Math.Max(page,1);pageSize=Math.Clamp(pageSize,1,100);var q=db.Orders.AsNoTracking().AsQueryable();if(!string.IsNullOrWhiteSpace(status))q=q.Where(o=>o.Status.Name==status);if(from.HasValue)q=q.Where(o=>o.OrderDate>=from);if(to.HasValue)q=q.Where(o=>o.OrderDate<to.Value.AddDays(1));if(orderId.HasValue)q=q.Where(o=>o.OrderId==orderId);if(!string.IsNullOrWhiteSpace(email))q=q.Where(o=>o.User.Email.Contains(email));var total=await q.CountAsync(ct);var items=await q.OrderByDescending(o=>o.OrderDate).Skip((page-1)*pageSize).Take(pageSize).Select(o=>new{ o.OrderId,o.OrderDate,o.Status.Name,o.TotalAmount,Customer=o.User.Email,Items=o.Items.Count}).ToListAsync(ct);return Ok(new{items,page,pageSize,totalCount=total}); }

    [HttpGet("orders/{id:int}"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> Order(int id,CancellationToken ct)
    { var o=await db.Orders.AsNoTracking().Include(x=>x.Status).Include(x=>x.User).Include(x=>x.Payments).Include(x=>x.Items).ThenInclude(x=>x.Variant).ThenInclude(x=>x.Product).SingleOrDefaultAsync(x=>x.OrderId==id,ct);if(o==null)return NotFound();return Ok(new{o.OrderId,o.OrderDate,status=o.Status.Name,o.TotalAmount,customer=new{o.User.UserId,o.User.FullName,o.User.Email},o.ShipName,o.ShipLine1,o.ShipLine2,o.ShipCity,o.ShipPostalCode,o.ShipCountry,items=o.Items.Select(i=>new{i.Variant.Product.Name,i.Quantity,i.UnitPrice,lineTotal=i.Quantity*i.UnitPrice}),payments=o.Payments.Select(p=>new{p.Method,p.Status,p.Amount,p.TransactionRef,p.PaidAt})}); }

    [HttpPatch("orders/{id:int}/status"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> ChangeStatus(int id, StatusRequest r, [FromServices] IValidator<StatusRequest> validator,CancellationToken ct)
    {
        var errors=await Validate(validator,r,ct);if(errors!=null)return errors;
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var o=await db.Orders.Include(x=>x.Status).Include(x=>x.Payments).SingleOrDefaultAsync(x=>x.OrderId==id,ct);if(o==null)return NotFound();
        var allowed=o.Status.Name switch{"Pending"=>new[]{"Paid"},"Paid"=>new[]{"Shipped"},"Shipped"=>new[]{"Delivered"},_=>Array.Empty<string>()};
        if(!allowed.Contains(r.Status,StringComparer.OrdinalIgnoreCase))return Conflict(new ProblemDetails{Status=409,Title="Invalid order status transition.",Detail=$"Allowed next statuses: {(allowed.Length==0?"none":string.Join(", ",allowed))}."});
        var target=await db.OrderStatuses.SingleOrDefaultAsync(x=>x.Name==r.Status,ct);if(target==null)return ValidationProblem(new Dictionary<string,string[]>{{"status",["Unknown status."]}});
        var from=o.Status.Name;o.Status=target;o.StatusId=target.StatusId;
        if(target.Name=="Delivered")foreach(var p in o.Payments.Where(p=>p.Method=="CashOnDelivery")){p.Status="Succeeded";p.PaidAt=PakistanClock.Now;p.UpdatedAt=PakistanClock.Now;p.UpdatedBy=User.GetUserId();}
        db.OrderStatusHistory.Add(new OrderStatusHistory{OrderId=id,FromStatus=from,ToStatus=target.Name,ChangedByUserId=User.GetUserId(),ChangedAt=PakistanClock.Now});
        try{await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);}catch(DbUpdateConcurrencyException){return ConflictProblem("Order or inventory changed concurrently. Refresh and retry.");}
        Log("order.status",id);return Ok(new{id,status=target.Name,allowedNextStatuses=Allowed(target.Name)});
    }

    [HttpGet("dashboard"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> Dashboard(CancellationToken ct)
    {var today=PakistanClock.Now.Date;var byStatus=await db.Orders.AsNoTracking().GroupBy(o=>o.Status.Name).Select(g=>new{status=g.Key,count=g.Count()}).ToListAsync(ct);var recent=await db.Orders.AsNoTracking().OrderByDescending(o=>o.OrderDate).Take(10).Select(o=>new{o.OrderId,o.OrderDate,status=o.Status.Name,o.TotalAmount,customer=o.User.Email}).ToListAsync(ct);var low=await db.ProductVariants.AsNoTracking().Where(v=>v.StockQty<=5).OrderBy(v=>v.StockQty).Take(100).Select(v=>new{v.VariantId,v.SKU,v.StockQty,product=v.Product.Name,size=v.Size.Label,color=v.Color.Name}).ToListAsync(ct);return Ok(new{ordersByStatus=byStatus,ordersToday=await db.Orders.CountAsync(o=>o.OrderDate>=today,ct),lowStockVariants=low,recentOrders=recent});}

    [HttpGet("funnel"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> Funnel(
        [FromQuery] DateOnly? startDate,
        [FromQuery] DateOnly? endDate,
        [FromQuery] string? deviceType,
        CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(PakistanClock.Now);
        var start = startDate ?? today.AddDays(-29);
        var end = endDate ?? today;
        var selectedDevice = string.IsNullOrWhiteSpace(deviceType) || deviceType == "all" ? null : deviceType;
        if (start > end || end == DateOnly.MaxValue)
            return ValidationProblem(new Dictionary<string, string[]> { ["dateRange"] = ["Enter a valid date range with the start on or before the end date."] });
        if (selectedDevice is not null && selectedDevice is not ("mobile" or "tablet" or "desktop"))
            return ValidationProblem(new Dictionary<string, string[]> { ["deviceType"] = ["Device type must be all, mobile, tablet, or desktop."] });

        var rangeStart = start.ToDateTime(TimeOnly.MinValue);
        var rangeEnd = end.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var orderedStages = new[] { "view_item", "add_to_cart", "view_cart", "begin_checkout", "purchase" };
        var eventCounts = await db.AnalyticsEvents.AsNoTracking()
            .Where(item => item.OccurredAt >= rangeStart && item.OccurredAt < rangeEnd &&
                orderedStages.Contains(item.EventName) &&
                (selectedDevice == null || item.DeviceType == selectedDevice))
            .GroupBy(item => item.EventName)
            .Select(group => new { EventName = group.Key, Count = group.Count() })
            .ToDictionaryAsync(item => item.EventName, item => item.Count, ct);
        var stageEvents = db.AnalyticsEvents.AsNoTracking()
            .Where(item => item.OccurredAt >= rangeStart && item.OccurredAt < rangeEnd &&
                item.SessionId.HasValue &&
                orderedStages.Contains(item.EventName) &&
                (selectedDevice == null || item.DeviceType == selectedDevice))
            .Select(item => new
            {
                item.AnalyticsEventId,
                item.SessionId,
                item.EventName,
                item.OccurredAt
            })
            .OrderBy(item => item.SessionId)
            .ThenBy(item => item.OccurredAt)
            .ThenBy(item => item.AnalyticsEventId);

        var sessionCounts = new int[orderedStages.Length];
        Guid? currentSessionId = null;
        var reachedStage = -1;
        void CountReachedStages()
        {
            for (var stage = 0; stage <= reachedStage; stage++)
                sessionCounts[stage]++;
        }
        await foreach (var item in stageEvents.AsAsyncEnumerable().WithCancellation(ct))
        {
            if (currentSessionId != item.SessionId)
            {
                if (currentSessionId.HasValue)
                    CountReachedStages();
                currentSessionId = item.SessionId;
                reachedStage = -1;
            }

            var nextStage = reachedStage + 1;
            if (nextStage < orderedStages.Length && item.EventName == orderedStages[nextStage])
                reachedStage = nextStage;
        }
        if (currentSessionId.HasValue)
            CountReachedStages();

        var labels = new[] { "Product viewed", "Item added to cart", "Cart viewed", "Checkout started", "Purchase completed" };
        var stages = orderedStages.Select((eventName, index) =>
        {
            var previous = index == 0 ? 0 : sessionCounts[index - 1];
            var dropOff = index == 0 ? 0 : previous - sessionCounts[index];
            return new FunnelStage(
                eventName,
                labels[index],
                sessionCounts[index],
                index == 0 || previous == 0 ? null : decimal.Round(sessionCounts[index] * 100m / previous, 1),
                dropOff,
                index == 0 || previous == 0 ? null : decimal.Round(dropOff * 100m / previous, 1))
            {
                Events = eventCounts.GetValueOrDefault(eventName)
            };
        }).ToArray();

        var orders = db.Orders.AsNoTracking()
            .Where(order => !order.IsDeleted && order.Status.Name != "Cancelled" &&
                order.OrderDate >= rangeStart && order.OrderDate < rangeEnd);
        if (selectedDevice is not null)
        {
            var purchaseEvents = db.AnalyticsEvents.AsNoTracking()
                .Where(item => item.EventName == "purchase" &&
                    item.OccurredAt >= rangeStart && item.OccurredAt < rangeEnd &&
                    item.DeviceType == selectedDevice && item.TransactionId != null);
            orders = orders.Where(order => purchaseEvents.Any(item =>
                item.TransactionId == order.OrderId.ToString()));
        }

        var orderCount = await orders.CountAsync(ct);
        var revenue = await orders.SumAsync(order => (decimal?)order.TotalAmount, ct) ?? 0;
        return Ok(new FunnelReport(start, end, selectedDevice, stages, orderCount, revenue));
    }

    [HttpPost("discounts/bulk"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> BulkDiscount(BulkDiscountRequest request, CancellationToken ct)
    {
        if (request.VariantIds.Count == 0 || request.VariantIds.Count > 500 || request.VariantIds.Distinct().Count() != request.VariantIds.Count || request.Percent is < 0 or > 100)
            return ValidationProblem(new Dictionary<string,string[]> { ["request"] = ["Select 1–500 unique variants and a discount from 0 to 100 percent."] });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var variants = await db.ProductVariants.Where(v => request.VariantIds.Contains(v.VariantId) && !v.IsDeleted).ToListAsync(ct);
        if (variants.Count != request.VariantIds.Count) return NotFound();
        foreach (var variant in variants) { variant.DiscountPercent = request.Remove ? null : request.Percent; variant.UpdatedAt = PakistanClock.Now; variant.UpdatedBy = User.GetUserId(); }
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return Ok(new { updated = variants.Count });
    }

    [HttpPost("discounts/preview"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> PreviewBulkDiscount(BulkDiscountRequest request, CancellationToken ct)
    {
        if (request.VariantIds.Count == 0 || request.VariantIds.Count > 500 || request.VariantIds.Distinct().Count() != request.VariantIds.Count || request.Percent is < 0 or > 100)
            return ValidationProblem(new Dictionary<string,string[]> { ["request"] = ["Select 1–500 unique variants and a discount from 0 to 100 percent."] });
        var variants = await db.ProductVariants.AsNoTracking().Where(v => request.VariantIds.Contains(v.VariantId) && !v.IsDeleted && !v.Product.IsDeleted)
            .Select(v => new { v.VariantId, v.ProductId, product = v.Product.Name, v.SKU, basePrice = v.PriceOverride ?? v.Product.BasePrice, v.DiscountPercent }).ToListAsync(ct);
        if (variants.Count != request.VariantIds.Count) return NotFound();
        var items = variants.Select(v =>
        {
            var oldPrice = v.DiscountPercent.HasValue ? v.basePrice * (100 - v.DiscountPercent.Value) / 100 : v.basePrice;
            var newPrice = request.Remove ? v.basePrice : v.basePrice * (100 - request.Percent) / 100;
            oldPrice = decimal.Round(oldPrice, 2, MidpointRounding.AwayFromZero);
            newPrice = decimal.Round(newPrice, 2, MidpointRounding.AwayFromZero);
            return new { v.VariantId, v.ProductId, productName = v.product, v.SKU, oldPrice, newPrice,
                warning = v.DiscountPercent.HasValue ? $"Existing {v.DiscountPercent}% discount will be replaced." : null };
        }).OrderBy(x => x.productName).ThenBy(x => x.SKU).ToList();
        var averageDrop = items.Count == 0 ? 0 : decimal.Round(items.Average(x => x.oldPrice - x.newPrice), 2, MidpointRounding.AwayFromZero);
        return Ok(new { affectedCount = items.Count, percent = request.Remove ? 0 : request.Percent, remove = request.Remove, averagePriceDrop = averageDrop, warnings = items.Where(x => x.warning != null).Select(x => x.warning).Distinct().ToArray(), items });
    }

    [HttpPost("restock/bulk"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> BulkRestock(BulkRestockRequest request, CancellationToken ct)
    {
        if (request.Items.Count == 0 || request.Items.Count > 500 || request.Items.Any(i => string.IsNullOrWhiteSpace(i.Sku) || i.Quantity <= 0))
            return ValidationProblem(new Dictionary<string,string[]> { ["items"] = ["Provide 1–500 SKU entries with positive quantities."] });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var variants = await db.ProductVariants.Where(v => request.Items.Select(i => i.Sku).Contains(v.SKU) && !v.IsDeleted).ToListAsync(ct);
        if (variants.Count != request.Items.Count || request.Items.Select(i => i.Sku).Distinct(StringComparer.OrdinalIgnoreCase).Count() != request.Items.Count)
            return ValidationProblem(new Dictionary<string,string[]> { ["items"] = ["Each SKU must match exactly one variant and appear once."] });
        foreach (var item in request.Items) { var variant = variants.Single(v => v.SKU == item.Sku); if ((long)variant.StockQty + item.Quantity > int.MaxValue) return ConflictProblem($"Restock exceeds the stock limit for {item.Sku}."); db.InventoryRestockLogs.Add(new InventoryRestockLog { VariantId = variant.VariantId, UserId = User.GetUserId(), QuantityAdded = item.Quantity, PreviousStock = variant.StockQty, RestockedAt = PakistanClock.Now }); variant.StockQty += item.Quantity; variant.UpdatedAt = PakistanClock.Now; variant.UpdatedBy = User.GetUserId(); }
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return Ok(new { updated = variants.Count });
    }

    [HttpPost("restock/parse"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> ParseRestock(RestockParseRequest request, [FromServices] IProductFilterInterpreter interpreter, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 10000)
            return ValidationProblem(new Dictionary<string,string[]> { ["text"] = ["Enter a restock list up to 10,000 characters."] });
        try
        {
            var json = await interpreter.InterpretAsync("Extract only SKU and positive integer quantity pairs from the manager's inventory restock input. Return JSON only in this exact shape: {\"items\":[{\"sku\":\"SKU\",\"quantity\":1}]}. Do not match products, invent values, or include explanations. If an entry is unclear, omit it.", request.Text, ct);
            using var doc = JsonDocument.Parse(json);
            var items = doc.RootElement.GetProperty("items").EnumerateArray().Select(x => new RestockLineRequest(x.GetProperty("sku").GetString() ?? "", x.GetProperty("quantity").GetInt32())).ToList();
            if (items.Count == 0 || items.Count > 500 || items.Any(x => string.IsNullOrWhiteSpace(x.Sku) || x.Quantity <= 0)) return BadRequest("AI could not extract valid SKU and quantity pairs.");
            return Ok(new { items });
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or HttpRequestException)
        {
            log.LogWarning(ex, "Restock list parsing failed");
            return Problem("Could not parse the restock list. Check AI configuration or enter SKU x quantity pairs directly.", statusCode: 503);
        }
    }

    [HttpGet("sales"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> Sales([FromQuery] string view = "monthly", [FromQuery] int period = 0, [FromQuery] int year = 0, CancellationToken ct = default)
    {
        var now = PakistanClock.Now; year = year == 0 ? now.Year : year; var month = view == "monthly" ? (period == 0 ? now.Month : period) : 1;
        if (view is not ("monthly" or "yearly") || year < 2000 || year > now.Year || month is < 1 or > 12) return BadRequest("Invalid sales period.");
        var start = new DateTime(year, month, 1); var end = view == "monthly" ? start.AddMonths(1) : new DateTime(year, 1, 1).AddYears(1);
        var rows = await db.OrderItems.AsNoTracking().Where(i => i.Order.OrderDate >= start && i.Order.OrderDate < end && i.Order.Status.Name != "Cancelled")
            .GroupBy(i => view == "monthly" ? i.Order.OrderDate.Day : i.Order.OrderDate.Month)
            .Select(g => new { bucket = g.Key, revenue = g.Sum(i => i.UnitPrice * i.Quantity), units = g.Sum(i => i.Quantity) }).ToListAsync(ct);
        var count = view == "monthly" ? DateTime.DaysInMonth(year, month) : 12;
        return Ok(new { view, year, month, items = Enumerable.Range(1, count).Select(i => new { bucket = i, revenue = rows.Where(r => r.bucket == i).Sum(r => r.revenue), units = rows.Where(r => r.bucket == i).Sum(r => r.units) }) });
    }

    [HttpGet("best-sellers"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> BestSellers(CancellationToken ct) => Ok(await db.OrderItems.AsNoTracking().Where(i => i.Order.Status.Name != "Cancelled")
        .GroupBy(i => new { i.Variant.ProductId, i.Variant.Product.Name }).Select(g => new { productId = g.Key.ProductId, name = g.Key.Name, unitsSold = g.Sum(i => i.Quantity), revenue = g.Sum(i => i.UnitPrice * i.Quantity) }).OrderByDescending(x => x.unitsSold).Take(5).ToListAsync(ct));

    [HttpGet("~/api/admin/dashboard"), Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> AdminDashboard(CancellationToken ct)
    {
        var today=PakistanClock.Now.Date;var start=today.AddDays(-29);
        var byStatus=await db.Orders.AsNoTracking().GroupBy(o=>o.Status.Name).Select(g=>new{status=g.Key,count=g.Count()}).ToListAsync(ct);
        var todayCount=await db.Orders.CountAsync(o=>o.OrderDate>=today,ct);
        var low=await db.ProductVariants.AsNoTracking().Where(v=>v.StockQty<=5).OrderBy(v=>v.StockQty).Take(100).Select(v=>new{v.VariantId,v.SKU,v.StockQty,product=v.Product.Name,size=v.Size.Label,color=v.Color.Name}).ToListAsync(ct);
        var recent=await db.Orders.AsNoTracking().OrderByDescending(o=>o.OrderDate).Take(10).Select(o=>new{o.OrderId,o.OrderDate,status=o.Status.Name,o.TotalAmount,customer=o.User.Email}).ToListAsync(ct);
        var sales=await db.Orders.AsNoTracking().Where(o=>o.OrderDate>=start&&o.Status.Name!="Cancelled").GroupBy(o=>o.OrderDate.Date).Select(g=>new{date=g.Key,revenue=g.Sum(o=>o.TotalAmount)}).ToListAsync(ct);
        var revenue=await db.Orders.AsNoTracking().Where(o=>o.Status.Name!="Cancelled").GroupBy(_=>1).Select(g=>new{today=g.Where(o=>o.OrderDate>=today).Sum(o=>o.TotalAmount),last7=g.Where(o=>o.OrderDate>=today.AddDays(-6)).Sum(o=>o.TotalAmount),last30=g.Where(o=>o.OrderDate>=start).Sum(o=>o.TotalAmount)}).SingleOrDefaultAsync(ct);
        var top=await db.OrderItems.AsNoTracking().Where(i=>i.Order.Status.Name!="Cancelled").GroupBy(i=>new{i.Variant.ProductId,i.Variant.Product.Name}).Select(g=>new{productId=g.Key.ProductId,name=g.Key.Name,units=g.Sum(i=>i.Quantity)}).OrderByDescending(x=>x.units).Take(5).ToListAsync(ct);
        return Ok(new{ordersByStatus=byStatus,ordersToday=todayCount,lowStockVariants=low,recentOrders=recent,revenue=new{today=revenue?.today??0,last7=revenue?.last7??0,last30=revenue?.last30??0},dailyRevenue=Enumerable.Range(0,30).Select(i=>{var d=start.AddDays(i);return new{date=d,revenue=sales.Where(x=>x.date==d).Sum(x=>x.revenue)};}),topProducts=top});
    }

    [HttpGet("categories"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> Categories(CancellationToken ct)=>Ok(await db.Categories.AsNoTracking().OrderBy(c=>c.Name).Select(c=>new{c.CategoryId,c.ParentCategoryId,c.Name}).ToListAsync(ct));
    [HttpPost("categories"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> CreateCategory(CategoryRequest r,[FromServices]IValidator<CategoryRequest> validator,CancellationToken ct){var e=await Validate(validator,r,ct);if(e!=null)return e;if(r.ParentCategoryId.HasValue&&!await db.Categories.AnyAsync(c=>c.CategoryId==r.ParentCategoryId,ct))return ValidationProblem(new Dictionary<string,string[]>{{"parentCategoryId",["Parent category does not exist."]}});var c=new Category{Name=r.Name.Trim(),ParentCategoryId=r.ParentCategoryId};db.Categories.Add(c);await db.SaveChangesAsync(ct);Log("category.create",c.CategoryId);return Created($"/api/manage/categories/{c.CategoryId}",new{c.CategoryId,c.ParentCategoryId,c.Name});}
    [HttpPut("categories/{id:int}"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> UpdateCategory(int id,CategoryRequest r,[FromServices]IValidator<CategoryRequest> validator,CancellationToken ct){var e=await Validate(validator,r,ct);if(e!=null)return e;var c=await db.Categories.FindAsync([id],ct);if(c==null)return NotFound();if(r.ParentCategoryId==id)return ConflictProblem("A category cannot be its own parent.");if(r.ParentCategoryId.HasValue){var parent=await db.Categories.FindAsync([r.ParentCategoryId.Value],ct);if(parent==null)return ValidationProblem(new Dictionary<string,string[]>{{"parentCategoryId",["Parent category does not exist."]}});while(parent!=null){if(parent.CategoryId==id)return ConflictProblem("Category hierarchy cannot contain a cycle.");parent=parent.ParentCategoryId.HasValue?await db.Categories.FindAsync([parent.ParentCategoryId.Value],ct):null;}}c.Name=r.Name.Trim();c.ParentCategoryId=r.ParentCategoryId;await db.SaveChangesAsync(ct);Log("category.update",id);return Ok(new{c.CategoryId,c.ParentCategoryId,c.Name});}
    [HttpDelete("categories/{id:int}"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> DeleteCategory(int id,CancellationToken ct){var c=await db.Categories.FindAsync([id],ct);if(c==null)return NotFound();if(await db.Categories.AnyAsync(x=>x.ParentCategoryId==id,ct)||await db.Products.AnyAsync(x=>x.CategoryId==id,ct))return ConflictProblem("Category has products or child categories and cannot be deleted.");db.Categories.Remove(c);await db.SaveChangesAsync(ct);Log("category.delete",id);return NoContent();}
    [HttpGet("sizes"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> Sizes(CancellationToken ct)=>Ok(await db.Sizes.AsNoTracking().OrderBy(s=>s.Label).Select(s=>new{s.SizeId,s.Label}).ToListAsync(ct));
    [HttpPost("sizes"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> CreateSize(NameRequest r,[FromServices]IValidator<NameRequest> validator,CancellationToken ct){var e=await Validate(validator,r,ct);if(e!=null)return e;var s=new Size{Label=r.Name.Trim()};db.Sizes.Add(s);await db.SaveChangesAsync(ct);Log("size.create",s.SizeId);return Created($"/api/manage/sizes/{s.SizeId}",new{s.SizeId,s.Label});}
    [HttpPut("sizes/{id:int}"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> UpdateSize(int id,NameRequest r,[FromServices]IValidator<NameRequest> validator,CancellationToken ct){var e=await Validate(validator,r,ct);if(e!=null)return e;var s=await db.Sizes.FindAsync([id],ct);if(s==null)return NotFound();s.Label=r.Name.Trim();await db.SaveChangesAsync(ct);Log("size.update",id);return Ok(new{s.SizeId,s.Label});}
    [HttpDelete("sizes/{id:int}"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> DeleteSize(int id,CancellationToken ct){var s=await db.Sizes.FindAsync([id],ct);if(s==null)return NotFound();if(await db.ProductVariants.AnyAsync(v=>v.SizeId==id,ct))return ConflictProblem("Size is used by product variants.");db.Sizes.Remove(s);await db.SaveChangesAsync(ct);Log("size.delete",id);return NoContent();}
    [HttpGet("colors"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> Colors(CancellationToken ct)=>Ok(await db.Colors.AsNoTracking().OrderBy(c=>c.Name).Select(c=>new{c.ColorId,c.Name}).ToListAsync(ct));
    [HttpPost("colors"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> CreateColor(ColorRequest r,[FromServices]IValidator<ColorRequest> validator,CancellationToken ct){var e=await Validate(validator,r,ct);if(e!=null)return e;var c=new Color{Name=r.Name.Trim()};db.Colors.Add(c);await db.SaveChangesAsync(ct);Log("color.create",c.ColorId);return Created($"/api/manage/colors/{c.ColorId}",new{c.ColorId,c.Name});}
    [HttpPut("colors/{id:int}"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> UpdateColor(int id,ColorRequest r,[FromServices]IValidator<ColorRequest> validator,CancellationToken ct){var e=await Validate(validator,r,ct);if(e!=null)return e;var c=await db.Colors.FindAsync([id],ct);if(c==null)return NotFound();c.Name=r.Name.Trim();await db.SaveChangesAsync(ct);Log("color.update",id);return Ok(new{c.ColorId,c.Name});}
    [HttpDelete("colors/{id:int}"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> DeleteColor(int id,CancellationToken ct){var c=await db.Colors.FindAsync([id],ct);if(c==null)return NotFound();if(await db.ProductVariants.AnyAsync(v=>v.ColorId==id,ct))return ConflictProblem("Color is used by product variants.");db.Colors.Remove(c);await db.SaveChangesAsync(ct);Log("color.delete",id);return NoContent();}

    [HttpPost("products/{id:int}/images"), Authorize(Policy = "StaffOnly")]
    [RequestSizeLimit(31_500_000)]
    public async Task<IActionResult> UploadImages(int id,[FromForm]List<IFormFile> files,CancellationToken ct)
    {var p=await db.Products.FindAsync([id],ct);if(p==null)return NotFound();if(files.Count is <1 or >6)return ValidationProblem(new Dictionary<string,string[]>{{"files",["Upload between 1 and 6 images."]}});var saved=new List<string>();var rows=new List<ProductImage>();try{var dir=Path.Combine(env.WebRootPath??Path.Combine(env.ContentRootPath,"wwwroot"),"images",SafePath(p.ProductCode));Directory.CreateDirectory(dir);foreach(var f in files){if(f.Length is <=0 or >5*1024*1024)throw new InvalidDataException("Each image must be between 1 byte and 5 MB.");var ext=ImageExtension(f);if(ext==null)throw new InvalidDataException("Only jpg, jpeg, png and webp images with matching content type and signature are allowed.");var name=Guid.NewGuid().ToString("N")+ext;var path=Path.Combine(dir,name);await using(var stream=System.IO.File.Create(path))await f.CopyToAsync(stream,ct);saved.Add(path);rows.Add(new ProductImage{ProductId=id,Url=$"/images/{SafePath(p.ProductCode)}/{name}",SortOrder=(await db.ProductImages.CountAsync(i=>i.ProductId==id,ct))+rows.Count});}if(!await db.ProductImages.AnyAsync(i=>i.ProductId==id,ct))rows[0].IsPrimary=true;db.ProductImages.AddRange(rows);await db.SaveChangesAsync(ct);}catch(InvalidDataException ex){foreach(var f in saved)System.IO.File.Delete(f);return ValidationProblem(new Dictionary<string,string[]>{{"files",[ex.Message]}});}catch{foreach(var f in saved)if(System.IO.File.Exists(f))System.IO.File.Delete(f);throw;}Log("product.images.upload",id);return Ok(rows.Select(i=>new{i.ImageId,i.Url,i.IsPrimary,i.SortOrder}));}

    [HttpPut("products/{id:int}/images/{imageId:int}/primary"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> Primary(int id,int imageId,CancellationToken ct){await using var tx=await db.Database.BeginTransactionAsync(ct);var rows=await db.ProductImages.Where(i=>i.ProductId==id).ToListAsync(ct);var selected=rows.SingleOrDefault(i=>i.ImageId==imageId);if(selected==null)return NotFound();foreach(var i in rows.Where(i=>i.IsPrimary))i.IsPrimary=false;await db.SaveChangesAsync(ct);selected.IsPrimary=true;await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);Log("product.image.primary",imageId);return NoContent();}
    [HttpPut("products/{id:int}/images/reorder"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> Reorder(int id,ImageOrderRequest r,[FromServices]IValidator<ImageOrderRequest> validator,CancellationToken ct){var e=await Validate(validator,r,ct);if(e!=null)return e;var rows=await db.ProductImages.Where(i=>i.ProductId==id).ToListAsync(ct);if(rows.Count!=r.ImageIds.Distinct().Count()||rows.Any(i=>!r.ImageIds.Contains(i.ImageId)))return ValidationProblem(new Dictionary<string,string[]>{{"imageIds",["Provide every image id exactly once for this product."]}});for(var n=0;n<r.ImageIds.Count;n++)rows.Single(i=>i.ImageId==r.ImageIds[n]).SortOrder=n;await db.SaveChangesAsync(ct);Log("product.images.reorder",id);return NoContent();}
    [HttpDelete("products/{id:int}/images/{imageId:int}"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> DeleteImage(int id,int imageId,CancellationToken ct){var row=await db.ProductImages.SingleOrDefaultAsync(i=>i.ProductId==id&&i.ImageId==imageId,ct);if(row==null)return NotFound();var wasPrimary=row.IsPrimary;var next=wasPrimary?await db.ProductImages.Where(i=>i.ProductId==id&&i.ImageId!=imageId).OrderBy(i=>i.SortOrder).FirstOrDefaultAsync(ct):null;var path=PhysicalImagePath(row.Url);await using var tx=await db.Database.BeginTransactionAsync(ct);db.ProductImages.Remove(row);await db.SaveChangesAsync(ct);if(next!=null){next.IsPrimary=true;await db.SaveChangesAsync(ct);}await tx.CommitAsync(ct);if(path!=null&&System.IO.File.Exists(path))System.IO.File.Delete(path);Log("product.image.delete",imageId);return NoContent();}

    [HttpGet("products/{id:int}/images"), Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> Images(int id,CancellationToken ct){if(!await db.Products.AnyAsync(p=>p.ProductId==id,ct))return NotFound();return Ok(await db.ProductImages.AsNoTracking().Where(i=>i.ProductId==id).OrderBy(i=>i.SortOrder).Select(i=>new{i.ImageId,i.Url,i.IsPrimary,i.SortOrder}).ToListAsync(ct));}

    private string? PhysicalImagePath(string url){if(!url.StartsWith("/images/",StringComparison.Ordinal))return null;var root=Path.GetFullPath(env.WebRootPath??Path.Combine(env.ContentRootPath,"wwwroot"));var path=Path.GetFullPath(Path.Combine(root,url.TrimStart('/').Replace('/',Path.DirectorySeparatorChar)));return path.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)?path:null;}
    private static string SafePath(string x)=>new string(x.Where(char.IsLetterOrDigit).ToArray());
    private static string? ImageExtension(IFormFile f){var b=new byte[12];using var s=f.OpenReadStream();var n=s.Read(b);var ct=f.ContentType.ToLowerInvariant();if(n>=3&&b[0]==0xff&&b[1]==0xd8&&b[2]==0xff&&ct=="image/jpeg")return ".jpg";if(n>=8&&b.Take(8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})&&ct=="image/png")return ".png";if(n>=12&&System.Text.Encoding.ASCII.GetString(b,0,4)=="RIFF"&&System.Text.Encoding.ASCII.GetString(b,8,4)=="WEBP"&&ct=="image/webp")return ".webp";return null;}
    private void Log(string action,int id)=>log.LogInformation("Management action {Action} by user {UserId} on {EntityId}",action,User.GetUserId(),id);
    private static object ProductDto(Product p)=>new{p.ProductId,p.ProductCode,p.Name,p.Description,p.CategoryId,p.BasePrice,p.IsActive};
    private static object VariantDto(ProductVariant v)=>new{v.VariantId,v.ProductId,v.SizeId,v.ColorId,v.SKU,v.PriceOverride,v.StockQty,v.RowVersion};
    private static string[] Allowed(string status)=>status switch{"Pending"=>["Paid"],"Paid"=>["Shipped"],"Shipped"=>["Delivered"],_=>[]};
    private bool TrySetVersion(ProductVariant variant,string token){try{var original=Convert.FromBase64String(token);if(original.Length!=8)return false;db.Entry(variant).Property(x=>x.RowVersion).OriginalValue=original;return true;}catch{return false;}}
    private static async Task<BadRequestObjectResult?> Validate<T>(IValidator<T> v,T request,CancellationToken ct){var result=await v.ValidateAsync(request,ct);return result.IsValid?null:new BadRequestObjectResult(new ValidationProblemDetails(result.Errors.GroupBy(e=>e.PropertyName).ToDictionary(g=>g.Key,g=>g.Select(e=>e.ErrorMessage).ToArray())));}
    private ConflictObjectResult ConflictProblem(string detail)=>Conflict(new ProblemDetails{Status=409,Title="Conflict",Detail=detail});
    private BadRequestObjectResult ValidationProblem(Dictionary<string,string[]> errors)=>new(new ValidationProblemDetails(errors){Status=400});
}

public sealed record ProductRequest(string ProductCode,string Name,string? Description,int CategoryId,decimal BasePrice);
public sealed record ActiveRequest(bool IsActive);
public sealed record VariantCreateRequest(int SizeId,int ColorId,string? Sku,decimal? PriceOverride,int StockQty);
public sealed record VariantUpdateRequest(decimal? PriceOverride,int StockQty,string RowVersion);
public sealed record BulkDiscountRequest(List<int> VariantIds, decimal Percent, bool Remove = false);
public sealed record RestockLineRequest(string Sku, int Quantity);
public sealed record BulkRestockRequest(List<RestockLineRequest> Items);
public sealed record RestockParseRequest(string Text);
public sealed record StockRequest(long? Delta,int? Set,string RowVersion);
public sealed record StatusRequest(string Status);
public sealed record ImageOrderRequest(IReadOnlyList<int> ImageIds);
public sealed record CategoryRequest(string Name,int? ParentCategoryId);
public sealed record NameRequest(string Name);
public sealed record ColorRequest(string Name);

public sealed class ProductRequestValidator:AbstractValidator<ProductRequest>{public ProductRequestValidator(){RuleFor(x=>x.ProductCode).NotEmpty().MaximumLength(50);RuleFor(x=>x.Name).NotEmpty().MaximumLength(200);RuleFor(x=>x.Description).MaximumLength(4000);RuleFor(x=>x.CategoryId).GreaterThan(0);RuleFor(x=>x.BasePrice).GreaterThan(0).LessThanOrEqualTo(10000000);}}
public sealed class ActiveRequestValidator:AbstractValidator<ActiveRequest>{public ActiveRequestValidator(){RuleFor(x=>x.IsActive).NotNull();}}
public sealed class VariantCreateRequestValidator:AbstractValidator<VariantCreateRequest>{public VariantCreateRequestValidator(){RuleFor(x=>x.SizeId).GreaterThan(0);RuleFor(x=>x.ColorId).GreaterThan(0);RuleFor(x=>x.Sku).MaximumLength(100);RuleFor(x=>x.PriceOverride).GreaterThan(0).When(x=>x.PriceOverride.HasValue);RuleFor(x=>x.StockQty).GreaterThanOrEqualTo(0);}}
public sealed class VariantUpdateRequestValidator:AbstractValidator<VariantUpdateRequest>{public VariantUpdateRequestValidator(){RuleFor(x=>x.PriceOverride).GreaterThan(0).When(x=>x.PriceOverride.HasValue);RuleFor(x=>x.StockQty).GreaterThanOrEqualTo(0);RuleFor(x=>x.RowVersion).NotEmpty();}}
public sealed class StockRequestValidator:AbstractValidator<StockRequest>{public StockRequestValidator(){RuleFor(x=>x).Must(x=>(x.Set.HasValue ^ x.Delta.HasValue)).WithMessage("Supply exactly one of delta or set.");RuleFor(x=>x.Set).GreaterThanOrEqualTo(0).When(x=>x.Set.HasValue);RuleFor(x=>x.RowVersion).NotEmpty();}}
public sealed class StatusRequestValidator:AbstractValidator<StatusRequest>{public StatusRequestValidator(){RuleFor(x=>x.Status).NotEmpty().MaximumLength(30);}}
public sealed class ImageOrderRequestValidator:AbstractValidator<ImageOrderRequest>{public ImageOrderRequestValidator(){RuleFor(x=>x.ImageIds).NotNull().Must(x=>x.Count<=100).WithMessage("Too many image ids.");}}
public sealed class CategoryRequestValidator:AbstractValidator<CategoryRequest>{public CategoryRequestValidator(){RuleFor(x=>x.Name).NotEmpty().MaximumLength(100);RuleFor(x=>x.ParentCategoryId).GreaterThan(0).When(x=>x.ParentCategoryId.HasValue);}}
public sealed class NameRequestValidator:AbstractValidator<NameRequest>{public NameRequestValidator(){RuleFor(x=>x.Name).NotEmpty().MaximumLength(30);}}
public sealed class ColorRequestValidator:AbstractValidator<ColorRequest>{public ColorRequestValidator(){RuleFor(x=>x.Name).NotEmpty().MaximumLength(100);}}
