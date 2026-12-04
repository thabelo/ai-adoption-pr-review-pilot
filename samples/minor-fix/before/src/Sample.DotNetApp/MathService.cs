namespace Sample.DotNetApp;

public class MathService
{
    public double Add(double a, double b) => a + b;

    public double Divide(double a, double b)
    {
        return a / b;
    }

    public int Modulo(int a, int b)
    {
        if (b == 0)
        {
            throw new ArgumentException("Divisor must not be zero.", nameof(b));
        }

        return a % b;
    }
}
