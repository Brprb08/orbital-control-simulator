using System;

public static partial class RendezvousPlanner
{
    // Gauss-Jordan elimination with partial pivoting on an augmented matrix.
    private static bool SolveLinear(double[,] augmentedMatrix, out double[] answer)
    {
        int dimension = augmentedMatrix.GetLength(0);
        answer = new double[dimension];
        for (int column = 0; column < dimension; column++)
        {
            int pivot = column;
            for (int i = column + 1; i < dimension; i++)
                if (Math.Abs(augmentedMatrix[i, column]) > Math.Abs(augmentedMatrix[pivot, column]))
                    pivot = i;
            if (Math.Abs(augmentedMatrix[pivot, column]) < 1e-12)
                return false;
            for (int j = column; j <= dimension; j++)
            {
                double previousValue = augmentedMatrix[column, j];
                augmentedMatrix[column, j] = augmentedMatrix[pivot, j];
                augmentedMatrix[pivot, j] = previousValue;
            }

            double divisor = augmentedMatrix[column, column];
            for (int j = column; j <= dimension; j++)
                augmentedMatrix[column, j] /= divisor;
            for (int i = 0; i < dimension; i++)
                if (i != column)
                {
                    double factor = augmentedMatrix[i, column];
                    for (int j = column; j <= dimension; j++)
                        augmentedMatrix[i, j] -= factor * augmentedMatrix[column, j];
                }
        }

        for (int i = 0; i < dimension; i++)
        {
            answer[i] = augmentedMatrix[i, dimension];
            if (!double.IsFinite(answer[i]))
                return false;
        }

        return true;
    }
}
