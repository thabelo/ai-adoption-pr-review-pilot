namespace Shop.Api.Orders;

public class OrderService
{
    private readonly IOrderRepository _repository;

    public OrderService(IOrderRepository repository)
    {
        _repository = repository;
    }

    public Order PlaceOrder(int customerId, int productId)
    {
        var order = new Order(customerId, productId, DateTime.UtcNow);
        _repository.Save(order);
        return order;
    }

    public decimal GetTotal(int orderId) => _repository.Get(orderId).Total;
}
